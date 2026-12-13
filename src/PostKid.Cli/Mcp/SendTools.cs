using System.ComponentModel;
using ModelContextProtocol.Server;
using PostKid.Core.Models;

namespace PostKid.Cli.Mcp;

/// <summary>Tools that send HTTP requests (recorded in the workspace history unless --no-history).</summary>
[McpServerToolType]
internal static class SendTools
{
    [McpServerTool(Name = "run_request", Title = "Run saved request", ReadOnly = false, Destructive = false, OpenWorld = true)]
    [Description("Sends a saved request exactly as PostKid would (variables, collection auth, workspace HTTP settings) and returns the response status, headers and body. The call is recorded in the workspace history.")]
    public static async Task<string> RunRequest(
        WorkspaceHost host,
        [Description("Request id, or its path \"Collection/Folder/Request name\".")] string request,
        [Description("Environment id or name to resolve variables with (default: the active environment; \"none\" for no environment).")] string? environment = null,
        [Description("Extra variables that override every scope, e.g. {\"userId\": \"42\"}.")] Dictionary<string, string>? variables = null,
        [Description("Timeout in seconds for this call (default: the workspace setting).")] int? timeoutSeconds = null,
        [Description("Maximum characters of the response body to return (0 = no limit).")] int maxBodyChars = Output.DefaultMaxBodyChars,
        CancellationToken ct = default)
    {
        var (item, col, _) = await host.GetItemAsync(request, ItemKind.Request, ct);
        var overrides = await host.BuildOverridesAsync(environment, variables, timeoutSeconds, ct);
        var settings = await host.GetSettingsAsync(ct);
        var result = await host.Runner.RunAsync(host.Workspace, settings, item.Request ?? new RequestDefinition(), col.Id, item.Id, overrides, ct);
        await host.NotifySentAsync(ct);
        return Output.ToJson(Output.Response(result, maxBodyChars));
    }

    [McpServerTool(Name = "send_request", Title = "Send HTTP request", ReadOnly = false, Destructive = false, OpenWorld = true)]
    [Description("Sends an ad-hoc HTTP request (not saved) and returns the response status, headers and body. {{variables}} are resolved from the active environment, the given collection and globals. Use save_request to keep it in a collection.")]
    public static async Task<string> SendRequest(
        WorkspaceHost host,
        [Description("Full URL; may contain {{variables}} and a query string.")] string url,
        [Description("HTTP method (GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS...).")] string method = "GET",
        [Description("Request headers, e.g. {\"Accept\": \"application/json\"}.")] Dictionary<string, string>? headers = null,
        [Description("Query parameters added to the URL.")] Dictionary<string, string>? query = null,
        [Description("Raw body text (JSON, XML, text...), or a file path for bodyType \"binary\".")] string? body = null,
        [Description("Body type: " + RequestInput.BodyTypes + ". Guessed from the body when omitted.")] string? bodyType = null,
        [Description("Fields for urlencoded / formdata bodies. For formdata, a value starting with @ is a file path.")] Dictionary<string, string>? formFields = null,
        [Description("Auth type: " + RequestInput.AuthTypes + ". \"inherit\" (default) uses the collection's auth when a collection is given.")] string? authType = null,
        [Description("Bearer token (or the API key value).")] string? authToken = null,
        [Description("Basic auth user name.")] string? authUsername = null,
        [Description("Basic auth password.")] string? authPassword = null,
        [Description("API key header or query parameter name (default X-API-Key).")] string? apiKeyName = null,
        [Description("API key value.")] string? apiKeyValue = null,
        [Description("Where the API key goes: header (default) or query.")] string? apiKeyIn = null,
        [Description("Collection (id or name) whose variables and auth apply.")] string? collection = null,
        [Description("Environment id or name (default: the active environment; \"none\" for no environment).")] string? environment = null,
        [Description("Extra variables that override every scope.")] Dictionary<string, string>? variables = null,
        [Description("Timeout in seconds for this call (default: the workspace setting).")] int? timeoutSeconds = null,
        [Description("Maximum characters of the response body to return (0 = no limit).")] int maxBodyChars = Output.DefaultMaxBodyChars,
        CancellationToken ct = default)
    {
        var definition = new RequestInput
        {
            Method = method, Url = url, Headers = headers, Query = query, Body = body, BodyType = bodyType, FormFields = formFields,
            AuthType = authType, AuthToken = authToken, AuthUsername = authUsername, AuthPassword = authPassword,
            ApiKeyName = apiKeyName, ApiKeyValue = apiKeyValue, ApiKeyIn = apiKeyIn,
        }.ApplyTo();

        string? collectionId = collection is null ? null : (await host.GetCollectionAsync(collection, ct)).Id;
        var overrides = await host.BuildOverridesAsync(environment, variables, timeoutSeconds, ct);
        var settings = await host.GetSettingsAsync(ct);
        var result = await host.Runner.RunAsync(host.Workspace, settings, definition, collectionId, null, overrides, ct);
        await host.NotifySentAsync(ct);
        return Output.ToJson(Output.Response(result, maxBodyChars));
    }
}
