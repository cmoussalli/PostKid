using System.Text.Json;
using System.Text.Json.Nodes;
using PostKid.Core.Http;
using PostKid.Core.Models;
using PostKid.Core.Text;

namespace PostKid.Cli;

/// <summary>The human-facing CLI commands (everything except `mcp`).</summary>
internal static class Commands
{
    private static readonly string[] RequestOptions = ["--env", "--var", "--include", "--output", "--timeout"];

    private static Task<WorkspaceHost> OpenAsync(CliArgs args, CancellationToken ct, bool mustExist = true) =>
        WorkspaceHost.OpenAsync(args.Get("--workspace"), new HostOptions { RecordHistory = !args.Has("--no-history") }, mustExist, ct);

    // ───────────── mcp-config ─────────────

    public static int McpConfig(CliArgs args)
    {
        args.EnsureOnly("--read-only");
        var exe = Environment.ProcessPath ?? "postkid";
        var mcpArgs = new JsonArray("mcp");
        if (args.Get("--workspace") is { } ws)
        {
            mcpArgs.Add("--workspace");
            mcpArgs.Add(Path.GetFullPath(ws));
        }
        if (args.Has("--read-only"))
            mcpArgs.Add("--read-only");
        if (args.Has("--no-history"))
            mcpArgs.Add("--no-history");

        var server = new JsonObject { ["command"] = exe, ["args"] = mcpArgs };
        var config = new JsonObject { ["mcpServers"] = new JsonObject { ["postkid"] = server.DeepClone() } };
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        Console.WriteLine("Claude Desktop / Cursor / Windsurf (claude_desktop_config.json, mcp.json):");
        Console.WriteLine(config.ToJsonString(options));
        Console.WriteLine();
        Console.WriteLine("VS Code (.vscode/mcp.json):");
        var vscode = new JsonObject { ["servers"] = new JsonObject { ["postkid"] = new JsonObject { ["type"] = "stdio", ["command"] = exe, ["args"] = mcpArgs.DeepClone() } } };
        Console.WriteLine(vscode.ToJsonString(options));
        Console.WriteLine();
        Console.WriteLine("Claude Code:");
        Console.WriteLine($"  claude mcp add postkid -- {QuoteArg(exe)} {string.Join(' ', mcpArgs.Select(a => QuoteArg(a!.GetValue<string>())))}");
        return 0;
    }

    private static string QuoteArg(string s) => s.Contains(' ') || s.Contains('"') ? "\"" + s.Replace("\"", "\\\"") + "\"" : s;

    // ───────────── workspace / list / envs / history ─────────────

    public static async Task<int> WorkspaceAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly();
        using var host = await OpenAsync(args, ct, mustExist: false);
        var ws = host.Workspace;
        var settings = await host.GetSettingsAsync(ct);
        var collections = await ws.GetCollectionsAsync(ct);
        var items = await ws.GetItemsAsync(null, ct);
        var envs = await ws.GetEnvironmentsAsync(false, ct);
        var active = envs.FirstOrDefault(e => e.Id == settings.ActiveEnvironmentId);

        if (args.Has("--json"))
        {
            Console.WriteLine(Output.ToJson(new
            {
                file = ws.FilePath, openedFrom = host.Origin, collections = collections.Count,
                requests = items.Count(i => i.Kind == ItemKind.Request), environments = envs.Count, activeEnvironment = active?.Name,
            }));
            return 0;
        }
        Console.WriteLine($"Workspace    {ws.FilePath}");
        Console.WriteLine($"             ({host.Origin})");
        Console.WriteLine($"Collections  {collections.Count}  ({items.Count(i => i.Kind == ItemKind.Request)} requests)");
        Console.WriteLine($"Environments {envs.Count}  (active: {active?.Name ?? "none"})");
        return 0;
    }

    public static async Task<int> ListAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly();
        using var host = await OpenAsync(args, ct);
        if (args.Positionals.Count < 2)
        {
            var collections = await host.Workspace.GetCollectionsAsync(ct);
            var items = (await host.Workspace.GetItemsAsync(null, ct)).ToLookup(i => i.CollectionId);
            if (args.Has("--json"))
            {
                Console.WriteLine(Output.ToJson(collections.Select(c => Output.CollectionSummary(c,
                    items[c.Id].Count(i => i.Kind == ItemKind.Request), items[c.Id].Count(i => i.Kind == ItemKind.Folder)))));
                return 0;
            }
            if (collections.Count == 0)
                Console.WriteLine("No collections.");
            foreach (var c in collections)
                Console.WriteLine($"{c.Name}  ({items[c.Id].Count(i => i.Kind == ItemKind.Request)} requests)  {Dim(c.Id)}");
            return 0;
        }

        var col = await host.GetCollectionAsync(string.Join(' ', args.Positionals.Skip(1)), ct);
        var paths = new ItemPaths(col, await host.Workspace.GetItemsAsync(col.Id, ct));
        if (args.Has("--json"))
        {
            Console.WriteLine(Output.ToJson(Output.CollectionDetail(paths)));
            return 0;
        }
        Console.WriteLine(col.Name);
        PrintTree(paths, null, "  ");
        return 0;
    }

    private static void PrintTree(ItemPaths paths, string? parentId, string indent)
    {
        foreach (var item in paths.ChildrenOf(parentId))
        {
            if (item.Kind == ItemKind.Folder)
            {
                Console.WriteLine($"{indent}{item.Name}/");
                PrintTree(paths, item.Id, indent + "  ");
            }
            else
            {
                Console.WriteLine($"{indent}{(item.Request?.Method ?? "GET"),-7} {item.Name}  {Dim(item.Request?.Url ?? "")}");
            }
        }
    }

    public static async Task<int> EnvironmentsAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly();
        using var host = await OpenAsync(args, ct);
        var settings = await host.GetSettingsAsync(ct);
        var envs = await host.Workspace.GetEnvironmentsAsync(true, ct);
        if (args.Has("--json"))
        {
            Console.WriteLine(Output.ToJson(envs.Select(e => Output.Environment(e, settings.ActiveEnvironmentId, includeValues: true))));
            return 0;
        }
        foreach (var e in envs)
        {
            var marker = e.Id == settings.ActiveEnvironmentId ? "* " : "  ";
            var count = e.Variables.Count(v => !v.IsEmpty);
            Console.WriteLine($"{marker}{e.Name}  ({count} variable{(count == 1 ? "" : "s")})  {Dim(e.IsGlobal ? "always applies" : e.Id)}");
        }
        return 0;
    }

    public static async Task<int> HistoryAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly("--limit");
        using var host = await OpenAsync(args, ct);
        var search = args.Positionals.Count > 1 ? string.Join(' ', args.Positionals.Skip(1)) : null;
        var entries = await host.Workspace.GetHistoryAsync(Math.Clamp(args.GetInt("--limit") ?? 20, 1, 500), search, ct);
        if (args.Has("--json"))
        {
            Console.WriteLine(Output.ToJson(entries.Select(Output.HistorySummary)));
            return 0;
        }
        foreach (var h in entries)
        {
            var status = h.Error is not null ? "ERR" : h.StatusCode?.ToString() ?? "-";
            Console.WriteLine($"{h.ExecutedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {status,3}  {h.Method,-7} {h.Url}  {Dim($"{h.DurationMs:0} ms  #{h.Id}")}");
        }
        return 0;
    }

    // ───────────── run / send / curl ─────────────

    public static async Task<int> RunAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly(RequestOptions);
        if (args.Positionals.Count < 2)
            throw new CliException("Usage: postkid run <request id or \"Collection/Folder/Request\">");
        using var host = await OpenAsync(args, ct);
        var (item, col, _) = await host.GetItemAsync(string.Join(' ', args.Positionals.Skip(1)), ItemKind.Request, ct);
        var overrides = await host.BuildOverridesAsync(args.Get("--env"), args.GetPairs("--var", '='), args.GetInt("--timeout"), ct);
        var settings = await host.GetSettingsAsync(ct);
        var result = await host.Runner.RunAsync(host.Workspace, settings, item.Request ?? new RequestDefinition(), col.Id, item.Id, overrides, ct);
        await host.NotifySentAsync(ct);
        return Print(result, args);
    }

    public static async Task<int> SendAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly([.. RequestOptions, "--header", "--data", "--body-type", "--form", "--bearer", "--collection", "--method"]);
        var positional = args.Positionals.Skip(1).ToList();
        string method, url;
        switch (positional.Count)
        {
            case 1:
                url = positional[0];
                method = args.Get("--method") ?? (args.Has("--data") || args.Has("--form") ? "POST" : "GET");
                break;
            case 2:
                (method, url) = (positional[0], positional[1]);
                break;
            default:
                throw new CliException("Usage: postkid send [METHOD] <URL> [-H \"Name: value\"] [-d body]");
        }

        var body = args.Get("--data");
        if (body is { Length: > 1 } && body[0] == '@' && !string.Equals(args.Get("--body-type"), "binary", StringComparison.OrdinalIgnoreCase))
        {
            var file = body[1..];
            if (!File.Exists(file))
                throw new CliException($"Body file not found: {file}");
            body = await File.ReadAllTextAsync(file, ct);
        }

        var input = new RequestInput
        {
            Method = method,
            Url = url,
            Headers = args.GetPairs("--header", ':'),
            Body = body,
            BodyType = args.Get("--body-type"),
            FormFields = args.GetPairs("--form", '='),
            AuthType = args.Has("--bearer") ? "bearer" : null,
            AuthToken = args.Get("--bearer"),
        };

        using var host = await OpenAsync(args, ct, mustExist: false);
        var definition = input.ApplyTo();
        string? collectionId = args.Get("--collection") is { } c ? (await host.GetCollectionAsync(c, ct)).Id : null;
        var overrides = await host.BuildOverridesAsync(args.Get("--env"), args.GetPairs("--var", '='), args.GetInt("--timeout"), ct);
        var settings = await host.GetSettingsAsync(ct);
        var result = await host.Runner.RunAsync(host.Workspace, settings, definition, collectionId, null, overrides, ct);
        await host.NotifySentAsync(ct);
        return Print(result, args);
    }

    public static async Task<int> CurlAsync(CliArgs args, CancellationToken ct)
    {
        args.EnsureOnly("--env", "--var");
        if (args.Positionals.Count < 2)
            throw new CliException("Usage: postkid curl <request id or \"Collection/Folder/Request\">");
        using var host = await OpenAsync(args, ct);
        var (item, col, _) = await host.GetItemAsync(string.Join(' ', args.Positionals.Skip(1)), ItemKind.Request, ct);
        var overrides = await host.BuildOverridesAsync(args.Get("--env"), args.GetPairs("--var", '='), null, ct);
        try
        {
            Console.WriteLine(await WorkspaceRunner.ToCurlAsync(host.Workspace, await host.GetSettingsAsync(ct), item.Request ?? new RequestDefinition(), col.Id, overrides, ct));
        }
        catch (RequestBuildException ex)
        {
            throw new CliException(ex.Message);
        }
        return 0;
    }

    /// <summary>Prints a response (body to stdout, status/headers to stderr unless --include) and returns the exit code.</summary>
    private static int Print(ResponseResult r, CliArgs args)
    {
        if (args.Has("--json"))
        {
            Console.WriteLine(Output.ToJson(Output.Response(r, maxBodyChars: 0)));
            return ExitCode(r);
        }

        if (r.Error is not null)
        {
            Console.Error.WriteLine($"postkid: {r.Error}");
            return 1;
        }

        var statusLine = $"HTTP/{r.HttpVersion ?? "1.1"} {r.StatusCode} {r.ReasonPhrase}".TrimEnd();
        var summary = $"{statusLine}  ({BodyFormatter.FormatDuration(r.Elapsed)}, {BodyFormatter.FormatSize(r.SizeBytes)})";
        if (args.Has("--include"))
        {
            Console.WriteLine(summary);
            foreach (var h in r.Headers)
                Console.WriteLine($"{h.Key}: {h.Value}");
            Console.WriteLine();
        }
        else if (!args.Has("--quiet"))
        {
            Console.Error.WriteLine(summary);
        }

        if (args.Get("--output") is { } output)
        {
            File.WriteAllBytes(output, r.Body);
            Console.Error.WriteLine($"Saved {BodyFormatter.FormatSize(r.SizeBytes)} to {Path.GetFullPath(output)}");
        }
        else if (r.Body.Length > 0)
        {
            var (text, _, note) = Output.BodyText(r, 0);
            if (text is not null)
                Console.WriteLine(text);
            else if (note is not null)
                Console.Error.WriteLine(note + " Use -o <file> to save it.");
        }
        return ExitCode(r);
    }

    private static int ExitCode(ResponseResult r) => r.Error is not null || r.StatusCode is null ? 1 : r.StatusCode >= 400 ? 2 : 0;

    private static string Dim(string text) =>
        Console.IsOutputRedirected || Environment.GetEnvironmentVariable("NO_COLOR") is not null ? text : $"\u001b[2m{text}\u001b[0m";
}
