using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace PostKid.Cli.Mcp;

/// <summary>`postkid mcp`: an MCP server over stdio exposing the workspace to AI assistants.</summary>
internal static class McpServerCommand
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        args.EnsureOnly("--read-only", "--log-level");
        var options = new HostOptions { ReadOnly = args.Has("--read-only"), RecordHistory = !args.Has("--no-history") };
        using var host = await WorkspaceHost.OpenAsync(args.Get("--workspace"), options);

        var logLevel = Enum.TryParse<LogLevel>(args.Get("--log-level") ?? "Warning", ignoreCase: true, out var lvl) ? lvl : LogLevel.Warning;

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = false, Args = [] });
        // stdout carries the MCP protocol: every log line must go to stderr.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(logLevel);

        builder.Services.AddSingleton(host);

        // Static tool classes must go through the IEnumerable<Type> overload. Careful: WithTools(typeof(X)) or a
        // Type[] argument binds to the generic WithTools<TTarget>(TTarget target) overload instead and registers nothing.
        IEnumerable<Type> toolTypes = options.ReadOnly
            ? [typeof(ReadTools), typeof(SendTools)]
            : [typeof(ReadTools), typeof(SendTools), typeof(EditTools)];

        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "postkid", Title = "PostKid", Version = Program.Version };
                o.ServerInstructions = Instructions(host);
            })
            .WithStdioServerTransport()
            .WithTools(toolTypes, Output.Json);

        Console.Error.WriteLine($"PostKid MCP server {Program.Version}: {host.Workspace.FilePath}{(options.ReadOnly ? " (read-only)" : "")}");
        await builder.Build().RunAsync();
        return 0;
    }

    private static string Instructions(WorkspaceHost host) => $$$"""
        PostKid is a local API client (like Postman). This server works on the PostKid workspace "{{{host.Workspace.FilePath}}}":
        collections of saved HTTP requests (with folders), environments, globals and the request history.
        Start with workspace_info / list_collections / find_requests. Requests are referenced by id or by path "Collection/Folder/Request".
        run_request sends a saved request; send_request sends an ad-hoc one. Both resolve {{variables}} (call variables > environment
        > collection > globals) and {{{(host.Options.RecordHistory ? "record the call in the history the desktop app shows" : "are not recorded in history (--no-history)")}}}.
        {{{(host.Options.ReadOnly
            ? "The server is read-only: it can read and send requests but not change collections or environments."
            : "save_request, create_collection, set_variable... change the workspace; a running desktop app reloads within a few seconds.")}}}
        Responses are returned as JSON with status, headers and a (possibly truncated) body.
        """;
}
