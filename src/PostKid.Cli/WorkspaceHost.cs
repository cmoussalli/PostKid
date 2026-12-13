using PostKid.Core.Http;
using PostKid.Core.Models;
using PostKid.Core.Storage;

namespace PostKid.Cli;

/// <summary>Options shared by the CLI commands and the MCP server.</summary>
internal sealed record HostOptions
{
    public bool ReadOnly { get; init; }
    public bool RecordHistory { get; init; } = true;
}

/// <summary>
/// The open workspace plus the lookups the CLI and MCP tools need. Settings are re-read on every call
/// because the desktop app may change them (active environment, timeout...) while the CLI is running.
/// </summary>
internal sealed class WorkspaceHost(Workspace workspace, string origin, HostOptions options) : IDisposable
{
    public Workspace Workspace { get; } = workspace;
    public string Origin { get; } = origin;
    public HostOptions Options { get; } = options;
    public WorkspaceRunner Runner { get; } = new();

    public static async Task<WorkspaceHost> OpenAsync(string? explicitPath, HostOptions options, bool mustExist = false, CancellationToken ct = default)
    {
        var (path, origin) = WorkspaceLocator.Resolve(explicitPath);
        if ((mustExist || options.ReadOnly) && !File.Exists(path))
            throw new CliException($"Workspace not found: {path}");
        try
        {
            var ws = await Workspace.OpenAsync(path, ct).ConfigureAwait(false);
            return new WorkspaceHost(ws, origin, options);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new CliException($"Could not open workspace \"{path}\": {ex.Message}");
        }
    }

    public Task<AppSettings> GetSettingsAsync(CancellationToken ct = default) => Workspace.GetSettingsAsync(ct);

    /// <summary>Tells a running desktop app that the workspace changed (it polls this stamp and reloads).</summary>
    public async Task NotifyChangedAsync(CancellationToken ct = default)
    {
        try
        {
            await Workspace.MarkExternalChangeAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            // Best effort: the app will still see the change after a restart.
        }
    }

    /// <summary><see cref="NotifyChangedAsync"/> after a request was sent, when it went to the history.</summary>
    public Task NotifySentAsync(CancellationToken ct = default) =>
        Options.RecordHistory ? NotifyChangedAsync(ct) : Task.CompletedTask;

    public void EnsureWritable()
    {
        if (Options.ReadOnly)
            throw new CliException("The PostKid server runs in read-only mode (--read-only): changes to the workspace are disabled.");
    }

    // ───────────── Collections ─────────────

    /// <summary>Finds a collection by id, or by name (case-insensitive) when the name is unique.</summary>
    public async Task<Collection> GetCollectionAsync(string idOrName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
            throw new CliException("A collection id or name is required.");
        idOrName = idOrName.Trim();
        if (await Workspace.GetCollectionAsync(idOrName, ct).ConfigureAwait(false) is { } byId)
            return byId;

        var matches = (await Workspace.GetCollectionsAsync(ct).ConfigureAwait(false))
            .Where(c => string.Equals(c.Name, idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new CliException($"No collection with id or name \"{idOrName}\". Use list_collections to see what exists."),
            _ => throw new CliException($"{matches.Count} collections are named \"{idOrName}\"; use the collection id instead ({string.Join(", ", matches.Select(m => m.Id))})."),
        };
    }

    // ───────────── Items ─────────────

    /// <summary>
    /// Finds a request (or folder) by item id, or by path "Collection/Folder/Request" (names, case-insensitive).
    /// </summary>
    public async Task<(CollectionItem Item, Collection Collection, ItemPaths Paths)> GetItemAsync(string idOrPath, ItemKind? kind = ItemKind.Request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idOrPath))
            throw new CliException("A request id or path (\"Collection/Folder/Request\") is required.");
        idOrPath = idOrPath.Trim();

        if (await Workspace.GetItemAsync(idOrPath, ct).ConfigureAwait(false) is { } byId)
        {
            var col = await Workspace.GetCollectionAsync(byId.CollectionId, ct).ConfigureAwait(false)
                      ?? throw new CliException($"Item {byId.Id} belongs to a missing collection.");
            var items = await Workspace.GetItemsAsync(col.Id, ct).ConfigureAwait(false);
            CheckKind(byId, kind, idOrPath);
            return (byId, col, new ItemPaths(col, items));
        }

        var segments = idOrPath.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
            throw new CliException($"No item with id \"{idOrPath}\". To use a path, write \"Collection/Folder/Request\".");

        var candidates = (await Workspace.GetCollectionsAsync(ct).ConfigureAwait(false))
            .Where(c => string.Equals(c.Name, segments[0], StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0)
            throw new CliException($"No collection named \"{segments[0]}\".");

        var found = new List<(CollectionItem, Collection, ItemPaths)>();
        foreach (var col in candidates)
        {
            var items = await Workspace.GetItemsAsync(col.Id, ct).ConfigureAwait(false);
            var paths = new ItemPaths(col, items);
            var wanted = string.Join('/', segments[1..]);
            found.AddRange(items
                .Where(i => (kind is null || i.Kind == kind) && string.Equals(paths.RelativePath(i), wanted, StringComparison.OrdinalIgnoreCase))
                .Select(i => (i, col, paths)));
        }

        return found.Count switch
        {
            1 => found[0],
            0 => throw new CliException($"No {(kind == ItemKind.Folder ? "folder" : kind == ItemKind.Request ? "request" : "item")} at \"{idOrPath}\". Use find_requests or get_collection to list them."),
            _ => throw new CliException($"\"{idOrPath}\" matches {found.Count} items; use an item id instead ({string.Join(", ", found.Select(f => f.Item1.Id))})."),
        };
    }

    private static void CheckKind(CollectionItem item, ItemKind? kind, string reference)
    {
        if (kind is { } k && item.Kind != k)
            throw new CliException($"\"{reference}\" is a {(item.Kind == ItemKind.Folder ? "folder" : "request")}, not a {(k == ItemKind.Folder ? "folder" : "request")}.");
    }

    // ───────────── Environments ─────────────

    /// <summary>Finds an environment by id or name; "globals" returns the Globals scope.</summary>
    public async Task<EnvironmentModel> GetEnvironmentAsync(string idOrName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
            throw new CliException("An environment id or name is required.");
        idOrName = idOrName.Trim();
        var all = await Workspace.GetEnvironmentsAsync(true, ct).ConfigureAwait(false);
        if (all.FirstOrDefault(e => e.Id == idOrName) is { } byId)
            return byId;
        if (string.Equals(idOrName, "globals", StringComparison.OrdinalIgnoreCase))
            return all.First(e => e.IsGlobal);
        var matches = all.Where(e => !e.IsGlobal && string.Equals(e.Name, idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new CliException($"No environment with id or name \"{idOrName}\". Use list_environments to see what exists."),
            _ => throw new CliException($"{matches.Count} environments are named \"{idOrName}\"; use the environment id instead."),
        };
    }

    /// <summary>
    /// Run overrides for an optional environment reference: null keeps the workspace's active environment,
    /// "none" (or "") uses no environment.
    /// </summary>
    public async Task<RunOverrides> BuildOverridesAsync(string? environment, IReadOnlyDictionary<string, string>? variables, int? timeoutSeconds = null, CancellationToken ct = default)
    {
        string? envId = null;
        if (environment is not null)
        {
            envId = string.IsNullOrWhiteSpace(environment) || string.Equals(environment.Trim(), "none", StringComparison.OrdinalIgnoreCase)
                ? ""
                : (await GetEnvironmentAsync(environment, ct).ConfigureAwait(false)) is { IsGlobal: false } env ? env.Id : "";
        }
        return new RunOverrides
        {
            EnvironmentId = envId,
            Variables = variables?.Select(kv => new KeyValueEntry(kv.Key, kv.Value)).ToList(),
            RecordHistory = Options.RecordHistory,
            TimeoutSeconds = timeoutSeconds,
        };
    }

    public void Dispose()
    {
        Runner.Dispose();
        Workspace.Close();
    }
}

/// <summary>Display paths ("Folder/Sub/Request") for the items of one collection.</summary>
internal sealed class ItemPaths
{
    private readonly Dictionary<string, CollectionItem> _byId;

    public Collection Collection { get; }
    public IReadOnlyList<CollectionItem> Items { get; }

    public ItemPaths(Collection collection, IReadOnlyList<CollectionItem> items)
    {
        Collection = collection;
        Items = items;
        _byId = items.ToDictionary(i => i.Id);
    }

    /// <summary>Path inside the collection, e.g. "Users/Get user".</summary>
    public string RelativePath(CollectionItem item)
    {
        var parts = new List<string> { item.Name };
        var guard = 0;
        for (var parent = item.ParentId; parent is not null && _byId.TryGetValue(parent, out var p) && guard++ < 64; parent = p.ParentId)
            parts.Add(p.Name);
        parts.Reverse();
        return string.Join('/', parts);
    }

    /// <summary>Path including the collection name, e.g. "Petstore/Users/Get user".</summary>
    public string FullPath(CollectionItem item) => Collection.Name + "/" + RelativePath(item);

    public IEnumerable<CollectionItem> ChildrenOf(string? parentId) =>
        Items.Where(i => i.ParentId == parentId).OrderBy(i => i.SortOrder).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase);
}
