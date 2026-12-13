using PostKid.Core.Http;
using PostKid.Core.Models;

namespace PostKid.App.Services;

/// <summary>
/// Resolves variables, sends a request and records it in history, against the workspace that is
/// currently open. The logic lives in <see cref="WorkspaceRunner"/> (PostKid.Core), shared with the CLI.
/// </summary>
public sealed class RequestRunner(WorkspaceService workspace) : IDisposable
{
    private readonly WorkspaceRunner _runner = new();

    public event EventHandler<HistoryEntry>? HistoryAdded
    {
        add => _runner.HistoryAdded += value;
        remove => _runner.HistoryAdded -= value;
    }

    public Task<ResponseResult> RunAsync(RequestDefinition definition, string? collectionId, string? sourceItemId, CancellationToken ct) =>
        _runner.RunAsync(workspace.Current, workspace.Settings, definition, collectionId, sourceItemId, null, ct);

    public Task<string> ToCurlAsync(RequestDefinition definition, string? collectionId) =>
        WorkspaceRunner.ToCurlAsync(workspace.Current, workspace.Settings, definition, collectionId);

    /// <summary>Variable scopes in priority order: active environment, collection, globals.</summary>
    public Task<(VariableResolver Variables, AuthConfig? InheritedAuth)> BuildContextAsync(string? collectionId) =>
        WorkspaceRunner.BuildContextAsync(workspace.Current, workspace.Settings, collectionId);

    /// <summary>A URL as typed (scheme added when missing), or an existing local file path left as is.</summary>
    public static string NormalizeLocation(string location) => WorkspaceRunner.NormalizeLocation(location);

    /// <summary>Downloads a text document with the app's HTTP settings; local file paths are read directly.</summary>
    public Task<string> FetchTextAsync(string location, CancellationToken ct = default) =>
        _runner.FetchTextAsync(workspace.Settings, location, ct);

    public void Dispose() => _runner.Dispose();
}
