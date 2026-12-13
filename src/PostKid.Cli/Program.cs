using System.Reflection;
using System.Text;
using PostKid.Cli;
using PostKid.Cli.Mcp;

namespace PostKid.Cli;

internal static class Program
{
    public static string Version { get; } =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static async Task<int> Main(string[] argv)
    {
        CliArgs args;
        try
        {
            args = CliArgs.Parse(argv);
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine($"postkid: {ex.Message}");
            return 1;
        }

        var command = args.Positionals.Count > 0 ? args.Positionals[0].ToLowerInvariant() : null;
        if (args.Has("--version") && command is null)
        {
            Console.WriteLine(Version);
            return 0;
        }
        if (command is null or "help" || args.Has("--help"))
        {
            PrintHelp();
            return command is null && !args.Has("--help") ? 1 : 0;
        }

        // stdout belongs to the protocol in `mcp`; elsewhere make sure non-ASCII output survives the console.
        if (command != "mcp")
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { }
        }

        using var cts = new CancellationTokenSource();
        if (command != "mcp")
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };
        }

        try
        {
            return command switch
            {
                "mcp" => await McpServerCommand.RunAsync(args),
                "mcp-config" => Commands.McpConfig(args),
                "workspace" or "info" => await Commands.WorkspaceAsync(args, cts.Token),
                "list" or "ls" => await Commands.ListAsync(args, cts.Token),
                "envs" or "environments" => await Commands.EnvironmentsAsync(args, cts.Token),
                "run" => await Commands.RunAsync(args, cts.Token),
                "send" => await Commands.SendAsync(args, cts.Token),
                "history" => await Commands.HistoryAsync(args, cts.Token),
                "curl" => await Commands.CurlAsync(args, cts.Token),
                "version" => PrintVersion(),
                _ => throw new CliException($"Unknown command \"{args.Positionals[0]}\". Run `postkid help`."),
            };
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine($"postkid: {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Console.Error.WriteLine("postkid: cancelled.");
            return 130;
        }
    }

    private static int PrintVersion()
    {
        Console.WriteLine(Version);
        return 0;
    }

    private static void PrintHelp() => Console.WriteLine($$"""
        PostKid {{Version}} - command line and MCP server for PostKid workspaces

        Usage: postkid <command> [options]

        MCP server
          mcp                      Serve the workspace to AI assistants over stdio (Model Context Protocol)
              --read-only          Only expose tools that read the workspace and send requests
              --log-level <level>  Trace, Debug, Information, Warning (default), Error (logs go to stderr)
          mcp-config               Print the snippet that registers postkid with Claude Desktop, Claude Code,
                                   VS Code, Cursor...

        Workspace
          workspace                Show which workspace file is used and what it contains
          list [collection]        List collections, or the requests of one collection
          envs                     List environments (and which one is active)
          history [-n 20] [text]   Show recently sent requests

        Requests
          run <request>            Send a saved request: id or "Collection/Folder/Request"
          send <METHOD> <URL>      Send an ad-hoc request
              -H "Name: value"     Header (repeatable)
              -d <body>|@file      Body (raw text, or @path to read a file)
              --body-type <type>   json, text, xml, html, javascript, urlencoded, formdata, binary
              --form key=value     urlencoded / formdata field (repeatable; formdata: key=@file)
              --bearer <token>     Bearer auth
              --collection <name>  Use the collection's variables and auth
          curl <request>           Print a saved request as a cURL command (variables resolved)

          Common to run / send / curl:
              -e, --env <name>     Environment to use ("none" for none; default: the active one)
              --var key=value      Variable that overrides every scope (repeatable)
              -i, --include        Print the status line and response headers
              -o, --output <file>  Write the response body to a file
              --timeout <seconds>  Override the workspace timeout
              --json               Print the full result as JSON
          Exit code: 0 for HTTP 1xx-3xx, 2 for HTTP 4xx/5xx, 1 when the request could not be sent.

        Global options
          -w, --workspace <file>   Workspace file (default: ${{WorkspaceLocator.EnvironmentVariable}}, else the file
                                   the desktop app last opened, else its default workspace)
          --no-history             Do not record sent requests in the workspace history
          --version                Print the version
        """);
}
