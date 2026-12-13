using System.ComponentModel;
using ModelContextProtocol.Server;
using PostKid.Core.Models;

namespace PostKid.Cli.Mcp;

/// <summary>Tools that only read the workspace.</summary>
[McpServerToolType]
internal static class ReadTools
{
    [McpServerTool(Name = "workspace_info", Title = "Workspace info", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Shows which PostKid workspace file is open, the active environment, HTTP settings and how many collections, requests and environments it holds. Call this first to get your bearings.")]
    public static async Task<string> WorkspaceInfo(WorkspaceHost host, CancellationToken ct)
    {
        var ws = host.Workspace;
        var settings = await host.GetSettingsAsync(ct);
        var collections = await ws.GetCollectionsAsync(ct);
        var items = await ws.GetItemsAsync(null, ct);
        var envs = await ws.GetEnvironmentsAsync(false, ct);
        var active = envs.FirstOrDefault(e => e.Id == settings.ActiveEnvironmentId);
        return Output.ToJson(new
        {
            file = ws.FilePath,
            openedFrom = host.Origin,
            readOnly = host.Options.ReadOnly,
            recordsHistory = host.Options.RecordHistory,
            activeEnvironment = active is null ? null : new { id = active.Id, name = active.Name },
            collections = collections.Count,
            requests = items.Count(i => i.Kind == ItemKind.Request),
            folders = items.Count(i => i.Kind == ItemKind.Folder),
            environments = envs.Count,
            settings = new
            {
                timeoutSeconds = settings.RequestTimeoutSeconds,
                followRedirects = settings.FollowRedirects,
                verifySsl = settings.VerifySsl,
                addDefaultHeaders = settings.AddDefaultHeaders,
            },
            variableLookupOrder = "call variables > environment > collection > globals; dynamic: {{$guid}}, {{$timestamp}}, {{$isoTimestamp}}, {{$randomInt}}",
        });
    }

    [McpServerTool(Name = "list_collections", Title = "List collections", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists every collection with its id, request and folder counts.")]
    public static async Task<string> ListCollections(WorkspaceHost host, CancellationToken ct)
    {
        var collections = await host.Workspace.GetCollectionsAsync(ct);
        var items = await host.Workspace.GetItemsAsync(null, ct);
        var byCollection = items.ToLookup(i => i.CollectionId);
        return Output.ToJson(collections.Select(c => Output.CollectionSummary(c,
            byCollection[c.Id].Count(i => i.Kind == ItemKind.Request),
            byCollection[c.Id].Count(i => i.Kind == ItemKind.Folder))));
    }

    [McpServerTool(Name = "get_collection", Title = "Get collection", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns a collection's variables, auth and its full tree of folders and requests (ids, methods, URLs).")]
    public static async Task<string> GetCollection(
        WorkspaceHost host,
        [Description("Collection id or exact name.")] string collection,
        CancellationToken ct)
    {
        var col = await host.GetCollectionAsync(collection, ct);
        var items = await host.Workspace.GetItemsAsync(col.Id, ct);
        return Output.ToJson(Output.CollectionDetail(new ItemPaths(col, items)));
    }

    [McpServerTool(Name = "find_requests", Title = "Find requests", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Searches saved requests by name, folder path, URL or method (case-insensitive). Every word of the query must match. An empty query lists all requests.")]
    public static async Task<string> FindRequests(
        WorkspaceHost host,
        [Description("Words to look for, e.g. \"users post\" or \"/orders\". Empty lists everything.")] string? query = null,
        [Description("Only search this collection (id or name).")] string? collection = null,
        [Description("Maximum number of results.")] int limit = 50,
        CancellationToken ct = default)
    {
        var collections = collection is null ? await host.Workspace.GetCollectionsAsync(ct) : [await host.GetCollectionAsync(collection, ct)];
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var results = new List<object>();
        var total = 0;
        foreach (var col in collections)
        {
            var paths = new ItemPaths(col, await host.Workspace.GetItemsAsync(col.Id, ct));
            foreach (var item in paths.Items.Where(i => i.Kind == ItemKind.Request))
            {
                var haystack = $"{paths.FullPath(item)} {item.Request?.Method} {item.Request?.Url}";
                if (!words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    continue;
                total++;
                if (results.Count < Math.Max(1, limit))
                    results.Add(Output.RequestSummary(item, paths));
            }
        }
        return Output.ToJson(new { total, results });
    }

    [McpServerTool(Name = "get_request", Title = "Get request", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns a saved request in full: method, URL, query params, headers, body, auth and notes. Variables like {{baseUrl}} are shown unresolved (use export_curl to see them resolved).")]
    public static async Task<string> GetRequest(
        WorkspaceHost host,
        [Description("Request id, or its path \"Collection/Folder/Request name\".")] string request,
        CancellationToken ct)
    {
        var (item, _, paths) = await host.GetItemAsync(request, ItemKind.Request, ct);
        return Output.ToJson(Output.RequestDetail(item, paths));
    }

    [McpServerTool(Name = "list_environments", Title = "List environments", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the environments and the Globals scope with their variables, and which environment is active.")]
    public static async Task<string> ListEnvironments(
        WorkspaceHost host,
        [Description("Include variable values (they may contain secrets). When false only the names are returned.")] bool includeValues = true,
        CancellationToken ct = default)
    {
        var settings = await host.GetSettingsAsync(ct);
        var envs = await host.Workspace.GetEnvironmentsAsync(true, ct);
        return Output.ToJson(envs.Select(e => Output.Environment(e, settings.ActiveEnvironmentId, includeValues)));
    }

    [McpServerTool(Name = "list_history", Title = "List history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists recently sent requests, newest first (method, URL, status, time).")]
    public static async Task<string> ListHistory(
        WorkspaceHost host,
        [Description("Maximum number of entries.")] int limit = 20,
        [Description("Filter by URL text or an exact HTTP method.")] string? search = null,
        CancellationToken ct = default)
    {
        var entries = await host.Workspace.GetHistoryAsync(Math.Clamp(limit, 1, 500), search, ct);
        return Output.ToJson(entries.Select(Output.HistorySummary));
    }

    [McpServerTool(Name = "get_history_entry", Title = "Get history entry", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one history entry: the request as it was sent and the stored response (headers and body, when the workspace keeps response bodies).")]
    public static async Task<string> GetHistoryEntry(
        WorkspaceHost host,
        [Description("History entry id (from list_history).")] long id,
        [Description("Maximum characters of the response body to return (0 = no limit).")] int maxBodyChars = Output.DefaultMaxBodyChars,
        CancellationToken ct = default)
    {
        var h = await host.Workspace.GetHistoryEntryAsync(id, ct) ?? throw new CliException($"No history entry {id}.");
        var response = Core.Http.ResponseResult.FromHistory(h);
        return Output.ToJson(new
        {
            id = h.Id,
            executedAt = h.ExecutedAt,
            requestId = h.SourceItemId,
            collectionId = h.CollectionId,
            sentRequest = new
            {
                method = h.Request.Method,
                url = h.Request.Url,
                headers = Output.Variables(h.Request.Headers),
                auth = Output.Auth(h.Request.Auth),
                body = h.Request.Body.Mode == BodyMode.Raw ? h.Request.Body.Raw : null,
            },
            resolvedUrl = h.Url,
            response = Output.Response(response, maxBodyChars, includeRequest: false),
        });
    }

    [McpServerTool(Name = "export_curl", Title = "Export as cURL", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Builds a cURL command for a saved request with variables and auth resolved, without sending it. Handy to check what would be sent.")]
    public static async Task<string> ExportCurl(
        WorkspaceHost host,
        [Description("Request id, or its path \"Collection/Folder/Request name\".")] string request,
        [Description("Environment id or name to resolve variables with (default: the active environment; \"none\" for no environment).")] string? environment = null,
        [Description("Extra variables that override every scope, e.g. {\"userId\": \"42\"}.")] Dictionary<string, string>? variables = null,
        CancellationToken ct = default)
    {
        var (item, col, _) = await host.GetItemAsync(request, ItemKind.Request, ct);
        var overrides = await host.BuildOverridesAsync(environment, variables, null, ct);
        var settings = await host.GetSettingsAsync(ct);
        try
        {
            return await Core.Http.WorkspaceRunner.ToCurlAsync(host.Workspace, settings, item.Request ?? new RequestDefinition(), col.Id, overrides, ct);
        }
        catch (Core.Http.RequestBuildException ex)
        {
            throw new CliException(ex.Message);
        }
    }
}
