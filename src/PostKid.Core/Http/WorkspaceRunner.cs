using PostKid.Core.Interop;
using PostKid.Core.Models;
using PostKid.Core.Storage;

namespace PostKid.Core.Http;

/// <summary>Per-call tweaks for <see cref="WorkspaceRunner"/> (used by the CLI / MCP server; the app passes none).</summary>
public sealed record RunOverrides
{
    /// <summary>Environment to resolve variables from. Null = the workspace's active environment; "" = no environment.</summary>
    public string? EnvironmentId { get; init; }

    /// <summary>Extra variables that win over every other scope.</summary>
    public IReadOnlyList<KeyValueEntry>? Variables { get; init; }

    /// <summary>Record the request in the workspace history (default true).</summary>
    public bool RecordHistory { get; init; } = true;

    /// <summary>Overrides the workspace timeout (seconds, 0 = none).</summary>
    public int? TimeoutSeconds { get; init; }
}

/// <summary>
/// Resolves variables against a workspace, sends a request and records it in history. Shared by the
/// desktop app and the <c>postkid</c> CLI / MCP server so both behave exactly the same. Thread safe.
/// </summary>
public sealed class WorkspaceRunner : IDisposable
{
    private RequestExecutor? _executor;
    private readonly Lock _gate = new();

    public event EventHandler<HistoryEntry>? HistoryAdded;

    public async Task<ResponseResult> RunAsync(
        Workspace workspace,
        AppSettings settings,
        RequestDefinition definition,
        string? collectionId,
        string? sourceItemId,
        RunOverrides? overrides = null,
        CancellationToken ct = default)
    {
        var (variables, inheritedAuth) = await BuildContextAsync(workspace, settings, collectionId, overrides, ct).ConfigureAwait(false);

        ResponseResult result;
        try
        {
            // Building may read files (form-data / binary bodies), keep it off the caller's (UI) thread.
            using var message = await Task.Run(() => RequestFactory.Build(definition, variables, inheritedAuth, settings.AddDefaultHeaders), ct).ConfigureAwait(false);
            result = await GetExecutor(settings, overrides?.TimeoutSeconds).SendAsync(message, ct).ConfigureAwait(false);
        }
        catch (RequestBuildException ex)
        {
            return new ResponseResult { Error = ex.Message, ResolvedMethod = definition.Method, ResolvedUrl = definition.Url };
        }
        catch (OperationCanceledException)
        {
            return new ResponseResult { Error = "Request cancelled.", Cancelled = true };
        }

        if (!result.Cancelled && overrides?.RecordHistory != false)
        {
            var entry = CreateHistoryEntry(definition, result, settings, collectionId, sourceItemId);
            try
            {
                await workspace.AddHistoryAsync(entry, settings.HistoryLimit, ct).ConfigureAwait(false);
                HistoryAdded?.Invoke(this, entry);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                // History is best effort; never fail the request because of it.
                System.Diagnostics.Debug.WriteLine($"History write failed: {ex.Message}");
            }
        }

        return result;
    }

    public static HistoryEntry CreateHistoryEntry(RequestDefinition definition, ResponseResult result, AppSettings settings, string? collectionId, string? sourceItemId)
    {
        var maxBody = Math.Max(0, settings.MaxHistoryBodyKb) * 1024;
        var keepBody = settings.SaveResponsesInHistory && result.Body.Length > 0;
        var truncated = keepBody && result.Body.Length > maxBody;
        return new HistoryEntry
        {
            ExecutedAt = DateTimeOffset.UtcNow,
            Method = result.ResolvedMethod ?? definition.Method,
            Url = result.ResolvedUrl ?? definition.Url,
            Request = definition.Clone(),
            SourceItemId = sourceItemId,
            CollectionId = collectionId,
            StatusCode = result.StatusCode,
            ReasonPhrase = result.ReasonPhrase,
            DurationMs = result.Elapsed.TotalMilliseconds,
            SizeBytes = result.SizeBytes,
            ResponseHeaders = [.. result.Headers],
            ResponseBody = keepBody ? (truncated ? result.Body[..maxBody] : result.Body) : null,
            ResponseTruncated = truncated,
            Error = result.Error,
        };
    }

    public static async Task<string> ToCurlAsync(Workspace workspace, AppSettings settings, RequestDefinition definition, string? collectionId, RunOverrides? overrides = null, CancellationToken ct = default)
    {
        var (variables, auth) = await BuildContextAsync(workspace, settings, collectionId, overrides, ct).ConfigureAwait(false);
        return CurlExporter.ToCurl(definition, variables, auth);
    }

    /// <summary>Variable scopes in priority order: overrides, environment, collection, globals.</summary>
    public static async Task<(VariableResolver Variables, AuthConfig? InheritedAuth)> BuildContextAsync(
        Workspace workspace, AppSettings settings, string? collectionId, RunOverrides? overrides = null, CancellationToken ct = default)
    {
        var environmentId = overrides?.EnvironmentId ?? settings.ActiveEnvironmentId;
        List<KeyValueEntry>? envVars = null;
        if (!string.IsNullOrEmpty(environmentId))
            envVars = (await workspace.GetEnvironmentAsync(environmentId, ct).ConfigureAwait(false))?.Variables;

        Collection? collection = null;
        if (!string.IsNullOrEmpty(collectionId))
            collection = await workspace.GetCollectionAsync(collectionId, ct).ConfigureAwait(false);

        var globals = await workspace.GetGlobalsAsync(ct).ConfigureAwait(false);
        return (new VariableResolver(overrides?.Variables, envVars, collection?.Variables, globals.Variables), collection?.Auth);
    }

    /// <summary>A URL as typed (scheme added when missing), or an existing local file path left as is.</summary>
    public static string NormalizeLocation(string location)
    {
        location = location.Trim();
        if (File.Exists(location) || (Uri.TryCreate(location, UriKind.Absolute, out var u) && u.IsFile))
            return location;
        return UrlHelper.EnsureScheme(location);
    }

    /// <summary>
    /// Downloads a text document (an OpenAPI definition...) with the workspace HTTP settings (timeout, TLS
    /// verification, redirects). Local file paths are read directly.
    /// </summary>
    public async Task<string> FetchTextAsync(AppSettings settings, string location, CancellationToken ct = default)
    {
        if (File.Exists(location))
            return await File.ReadAllTextAsync(location, ct).ConfigureAwait(false);
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.IsFile)
            return await File.ReadAllTextAsync(uri.LocalPath, ct).ConfigureAwait(false);

        using var message = new HttpRequestMessage(HttpMethod.Get, location);
        message.Headers.TryAddWithoutValidation("Accept", "application/json, */*;q=0.8");
        var result = await GetExecutor(settings).SendAsync(message, ct).ConfigureAwait(false);
        if (result.Error is not null)
            throw new HttpRequestException(result.Error);
        if (result.StatusCode is < 200 or >= 300)
            throw new HttpRequestException($"{location} returned HTTP {result.StatusCode} {result.ReasonPhrase}".TrimEnd());
        return result.GetText();
    }

    private RequestExecutor GetExecutor(AppSettings settings, int? timeoutOverride = null)
    {
        var options = ExecutorOptions.From(settings);
        if (timeoutOverride is { } t)
            options = options with { TimeoutSeconds = Math.Max(0, t) };
        lock (_gate)
        {
            if (_executor is null || _executor.Options != options)
            {
                // The old executor may still serve in-flight requests; let the GC collect it.
                _executor = new RequestExecutor(options);
            }
            return _executor;
        }
    }

    public void Dispose() => _executor?.Dispose();
}
