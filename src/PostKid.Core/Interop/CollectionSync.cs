using System.Text.Json;
using PostKid.Core.Http;
using PostKid.Core.Models;

namespace PostKid.Core.Interop;

/// <summary>The outcome of re-syncing a collection with a fresh import of its source definition.</summary>
public sealed class SyncResult
{
    public required Collection Collection { get; init; }
    /// <summary>Items to insert or update, folders before the requests they contain.</summary>
    public List<CollectionItem> Upserts { get; } = [];
    public List<string> Deletes { get; } = [];

    /// <summary>Labels ("GET /pets") of endpoints that are new in the definition.</summary>
    public List<string> Added { get; } = [];
    /// <summary>Endpoints whose saved request changed because the definition changed.</summary>
    public List<string> Updated { get; } = [];
    /// <summary>Endpoints gone from the definition and deleted.</summary>
    public List<string> Removed { get; } = [];
    /// <summary>Endpoints gone from the definition but kept (locally edited, or removal declined); they are no longer linked.</summary>
    public List<string> Kept { get; } = [];
    /// <summary>Endpoints gone from the definition that have no local edits (deleted only when removal is requested).</summary>
    public int RemovableCount { get; set; }
    /// <summary>Number of fields where both the definition and the local copy changed; the local value was kept.</summary>
    public int Conflicts { get; set; }
    /// <summary>Collection variables / auth / description changed.</summary>
    public bool CollectionChanged { get; set; }
    /// <summary>Ids of existing request items whose content changed (open tabs should reload them).</summary>
    public HashSet<string> ChangedItemIds { get; } = [];

    public bool HasChanges => Added.Count > 0 || Updated.Count > 0 || Removed.Count > 0 || Kept.Count > 0 || CollectionChanged;
}

/// <summary>
/// Three-way merge of a synced collection: the <b>base</b> is what the previous sync generated
/// (stored in <see cref="ItemSource"/> / <see cref="CollectionSource"/>), <b>mine</b> is the
/// collection as the user edited it, <b>theirs</b> is a fresh import. Fields the user did not touch
/// follow the definition; fields the user edited are kept.
/// </summary>
public static class CollectionSync
{
    /// <param name="deleteRemoved">
    /// Delete endpoints that disappeared from the definition (only those without local edits).
    /// When false, they are kept and unlinked.
    /// </param>
    public static SyncResult Merge(Collection current, IReadOnlyList<CollectionItem> currentItems, ImportedCollection incoming, bool deleteRemoved)
    {
        var collection = CloneCollection(current);
        var items = currentItems.Select(CloneItem).ToList();
        var result = new SyncResult { Collection = collection };
        var conflicts = 0;

        // ── Collection level ──
        var baseSource = current.Source;
        var theirsCollection = incoming.Collection;
        var mergedVars = MergeList(collection.Variables, baseSource?.Variables, theirsCollection.Variables, ref conflicts);
        var mergedAuth = Pick(collection.Auth, baseSource?.Auth, theirsCollection.Auth, SameAuth, ref conflicts);
        var mergedDescription = Pick(collection.Description, baseSource?.Description, theirsCollection.Description, SameText, ref conflicts);
        result.CollectionChanged = !SameEntries(mergedVars, collection.Variables) || !SameAuth(mergedAuth, collection.Auth)
                                   || !SameText(mergedDescription, collection.Description);
        collection.Variables = mergedVars;
        collection.Auth = OpenApiImporter.CloneAuth(mergedAuth);
        collection.Description = mergedDescription;
        var newSource = theirsCollection.Source ?? new CollectionSource();
        newSource.Url = string.IsNullOrEmpty(newSource.Url) ? baseSource?.Url ?? "" : newSource.Url;
        collection.Source = newSource;

        // ── Index the current tree ──
        var linked = new Dictionary<string, CollectionItem>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.Source is { Key.Length: > 0 } s)
                linked.TryAdd(s.Key, item);
        }
        var parentOf = items.ToDictionary(i => i.Id, i => i.ParentId);
        var nextSort = new Dictionary<string, int>(StringComparer.Ordinal);
        int NextSort(string? parentId)
        {
            var key = parentId ?? "";
            if (!nextSort.TryGetValue(key, out var next))
                next = items.Where(i => i.ParentId == parentId).Select(i => i.SortOrder + 1).DefaultIfEmpty(0).Max();
            nextSort[key] = next + 1;
            return next;
        }

        var upsertFolders = new List<CollectionItem>();
        var upsertRequests = new List<CollectionItem>();

        // ── Folders ──
        var folderIdByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in incoming.Items.Where(i => i.Kind == ItemKind.Folder && i.Source is not null))
        {
            var key = folder.Source!.Key;
            if (linked.TryGetValue(key, out var existing) && existing.Kind == ItemKind.Folder)
            {
                folderIdByKey[key] = existing.Id;
                var name = existing.Name == existing.Source!.Name ? folder.Name : existing.Name;
                if (name != existing.Name || existing.Source.Name != folder.Source.Name)
                {
                    existing.Name = name;
                    existing.Source = CloneSource(folder.Source);
                    upsertFolders.Add(existing);
                }
            }
            else
            {
                var created = new CollectionItem
                {
                    CollectionId = collection.Id,
                    Kind = ItemKind.Folder,
                    Name = folder.Name,
                    SortOrder = NextSort(null),
                    Source = CloneSource(folder.Source),
                };
                parentOf[created.Id] = null;
                folderIdByKey[key] = created.Id;
                upsertFolders.Add(created);
            }
        }
        string? FolderId(string? folderKey) =>
            folderKey is not null && folderIdByKey.TryGetValue(folderKey, out var id) ? id : null;
        string? OldFolderId(string? folderKey) =>
            folderKey is not null && linked.TryGetValue(folderKey, out var f) && f.Kind == ItemKind.Folder ? f.Id : null;

        // ── Requests ──
        var incomingKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var theirs in incoming.Items.Where(i => i.Kind == ItemKind.Request && i.Source is not null && i.Request is not null))
        {
            var key = theirs.Source!.Key;
            incomingKeys.Add(key);
            var targetParent = FolderId(theirs.Source.FolderKey);

            if (linked.TryGetValue(key, out var mine) && mine.Kind == ItemKind.Request)
            {
                var baseItem = mine.Source!;
                var before = Serialize(mine.Request);
                var merged = MergeRequest(mine.Request ?? new RequestDefinition(), baseItem.Request, theirs.Request!, ref conflicts);
                var name = baseItem.Name.Length > 0 && mine.Name == baseItem.Name ? theirs.Name : mine.Name;

                // Follow a tag change only if the user did not move the request themselves.
                var parent = mine.ParentId;
                if (theirs.Source.FolderKey != baseItem.FolderKey && mine.ParentId == OldFolderId(baseItem.FolderKey))
                    parent = targetParent;

                var contentChanged = Serialize(merged) != before;
                var visibleChange = contentChanged || name != mine.Name || parent != mine.ParentId;
                var sourceChanged = Serialize(theirs.Source) != Serialize(baseItem);
                if (!visibleChange && !sourceChanged)
                    continue;

                if (parent != mine.ParentId)
                {
                    mine.ParentId = parent;
                    mine.SortOrder = NextSort(parent);
                    parentOf[mine.Id] = parent;
                }
                mine.Name = name;
                mine.Request = merged;
                mine.Source = CloneSource(theirs.Source);
                upsertRequests.Add(mine);
                if (visibleChange)
                    result.Updated.Add(key);
                if (contentChanged || name != baseItem.Name)
                    result.ChangedItemIds.Add(mine.Id);
            }
            else
            {
                var created = new CollectionItem
                {
                    CollectionId = collection.Id,
                    ParentId = targetParent,
                    Kind = ItemKind.Request,
                    Name = theirs.Name,
                    SortOrder = NextSort(targetParent),
                    Request = theirs.Request!.Clone(),
                    Source = CloneSource(theirs.Source),
                };
                parentOf[created.Id] = targetParent;
                upsertRequests.Add(created);
                result.Added.Add(key);
            }
        }

        // ── Endpoints removed from the definition ──
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, mine) in linked)
        {
            if (mine.Kind != ItemKind.Request || incomingKeys.Contains(key))
                continue;
            var edited = mine.Source!.Request is null || mine.Name != mine.Source.Name
                         || !SameRequest(mine.Request ?? new RequestDefinition(), mine.Source.Request);
            if (!edited)
                result.RemovableCount++;
            if (deleteRemoved && !edited)
            {
                deleted.Add(mine.Id);
                result.Deletes.Add(mine.Id);
                result.Removed.Add(key);
            }
            else
            {
                mine.Source = null; // keep it as a regular, unlinked request
                upsertRequests.Add(mine);
                result.Kept.Add(key);
            }
        }

        // Folders whose tag disappeared: delete when empty, otherwise unlink.
        var incomingFolderKeys = incoming.Items.Where(i => i.Kind == ItemKind.Folder && i.Source is not null).Select(i => i.Source!.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, folder) in linked.Where(kv => kv.Value.Kind == ItemKind.Folder && !incomingFolderKeys.Contains(kv.Key)).ToList())
        {
            var hasChildren = parentOf.Any(kv => kv.Value == folder.Id && !deleted.Contains(kv.Key));
            if (!hasChildren && deleteRemoved)
            {
                deleted.Add(folder.Id);
                result.Deletes.Add(folder.Id);
            }
            else
            {
                folder.Source = null;
                upsertFolders.Add(folder);
            }
        }

        result.Upserts.AddRange(upsertFolders);
        result.Upserts.AddRange(upsertRequests);
        result.Conflicts = conflicts;
        return result;
    }

    // ───────────── Request merge ─────────────

    internal static RequestDefinition MergeRequest(RequestDefinition mine, RequestDefinition? @base, RequestDefinition theirs, ref int conflicts)
    {
        var path = Pick(UrlHelper.Split(mine.Url).BaseUrl, @base is null ? null : UrlHelper.Split(@base.Url).BaseUrl,
            UrlHelper.Split(theirs.Url).BaseUrl, SameText, ref conflicts);
        var query = MergeList(mine.QueryParams, @base?.QueryParams, theirs.QueryParams, ref conflicts);
        var body = Pick(mine.Body, @base?.Body, theirs.Body, SameBody, ref conflicts);
        var auth = Pick(mine.Auth, @base?.Auth, theirs.Auth, SameAuth, ref conflicts);
        var description = Pick(mine.Description, @base?.Description, theirs.Description, SameText, ref conflicts);

        return new RequestDefinition
        {
            Method = theirs.Method,
            Url = UrlHelper.WithQuery(path, query),
            QueryParams = query,
            Headers = MergeList(mine.Headers, @base?.Headers, theirs.Headers, ref conflicts),
            Body = CloneBody(body),
            Auth = OpenApiImporter.CloneAuth(auth),
            Description = description,
        };
    }

    /// <summary>
    /// Takes <paramref name="theirs"/> when the local value still equals the base, otherwise keeps <paramref name="mine"/>.
    /// Without a base everything local is considered an edit.
    /// </summary>
    private static T Pick<T>(T mine, T? @base, T theirs, Func<T?, T?, bool> same, ref int conflicts)
    {
        if (@base is null)
            return same(mine, theirs) || mine is null ? theirs : mine;
        if (same(mine, @base))
            return theirs;
        if (!same(theirs, @base) && !same(mine, theirs))
            conflicts++;
        return mine;
    }

    /// <summary>Merges key/value rows by key (case-insensitive), keeping the local order and appending new rows.</summary>
    internal static List<KeyValueEntry> MergeList(List<KeyValueEntry> mine, List<KeyValueEntry>? @base, List<KeyValueEntry> theirs, ref int conflicts)
    {
        var baseMap = ToMap(@base ?? []);
        var theirsMap = ToMap(theirs);
        var result = new List<KeyValueEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in mine)
        {
            if (string.IsNullOrEmpty(m.Key) || !seen.Add(m.Key))
            {
                result.Add(OpenApiImporter.CloneEntry(m));
                continue;
            }
            baseMap.TryGetValue(m.Key, out var b);
            if (theirsMap.TryGetValue(m.Key, out var t))
            {
                if (b is not null && SameEntry(m, b))
                {
                    result.Add(OpenApiImporter.CloneEntry(t));
                }
                else
                {
                    if (b is not null && !SameEntry(t, b) && !SameEntry(m, t))
                        conflicts++;
                    result.Add(OpenApiImporter.CloneEntry(m));
                }
            }
            else if (b is null || !SameEntry(m, b))
            {
                result.Add(OpenApiImporter.CloneEntry(m)); // added or edited locally: keep
            }
            // else: removed from the definition and untouched locally: drop
        }

        foreach (var t in theirs)
        {
            if (string.IsNullOrEmpty(t.Key) || seen.Contains(t.Key))
                continue;
            if (baseMap.ContainsKey(t.Key))
                continue; // the user deleted it: respect that
            seen.Add(t.Key);
            result.Add(OpenApiImporter.CloneEntry(t));
        }
        return result;
    }

    private static Dictionary<string, KeyValueEntry> ToMap(List<KeyValueEntry> list)
    {
        var map = new Dictionary<string, KeyValueEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
            if (!string.IsNullOrEmpty(e.Key))
                map.TryAdd(e.Key, e);
        return map;
    }

    // ───────────── Equality (tolerant of how the editor re-saves things) ─────────────

    private static bool SameEntry(KeyValueEntry a, KeyValueEntry b) =>
        a.Value == b.Value && a.Enabled == b.Enabled && a.IsFile == b.IsFile;

    private static bool SameEntries(List<KeyValueEntry> a, List<KeyValueEntry> b) =>
        a.Count == b.Count && a.Zip(b).All(p => string.Equals(p.First.Key, p.Second.Key, StringComparison.OrdinalIgnoreCase) && SameEntry(p.First, p.Second));

    private static string Normalize(string? s) => (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    private static bool SameText(string? a, string? b) => Normalize(a) == Normalize(b);

    private static bool SameAuth(AuthConfig? a, AuthConfig? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        if (a.Type != b.Type)
            return false;
        return a.Type switch
        {
            AuthType.Bearer => a.BearerToken == b.BearerToken,
            AuthType.Basic => a.Username == b.Username && a.Password == b.Password,
            AuthType.ApiKey => a.ApiKeyName == b.ApiKeyName && a.ApiKeyValue == b.ApiKeyValue && a.ApiKeyLocation == b.ApiKeyLocation,
            _ => true,
        };
    }

    private static bool SameBody(RequestBody? a, RequestBody? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        if (a.Mode != b.Mode)
            return false;
        return a.Mode switch
        {
            BodyMode.Raw => a.RawLanguage == b.RawLanguage && SameText(a.Raw, b.Raw),
            BodyMode.UrlEncoded => SameEntries(a.UrlEncoded, b.UrlEncoded),
            BodyMode.FormData => SameEntries(a.FormData, b.FormData),
            BodyMode.Binary => (a.BinaryFilePath ?? "") == (b.BinaryFilePath ?? ""),
            _ => true,
        };
    }

    private static bool SameRequest(RequestDefinition a, RequestDefinition b) =>
        a.Method == b.Method && SameText(a.Url, b.Url) && SameEntries(a.QueryParams, b.QueryParams) && SameEntries(a.Headers, b.Headers)
        && SameBody(a.Body, b.Body) && SameAuth(a.Auth, b.Auth) && SameText(a.Description, b.Description);

    // ───────────── Cloning ─────────────

    private static string Serialize(RequestDefinition? r) => r is null ? "" : JsonSerializer.Serialize(r, CoreJson.Default.RequestDefinition);
    private static string Serialize(ItemSource s) => JsonSerializer.Serialize(s, CoreJson.Default.ItemSource);

    private static ItemSource CloneSource(ItemSource s) =>
        JsonSerializer.Deserialize(Serialize(s), CoreJson.Default.ItemSource)!;

    private static RequestBody CloneBody(RequestBody b) =>
        new RequestDefinition { Body = b }.Clone().Body;

    private static Collection CloneCollection(Collection c) => new()
    {
        Id = c.Id,
        Name = c.Name,
        Description = c.Description,
        Variables = c.Variables.Select(OpenApiImporter.CloneEntry).ToList(),
        Auth = OpenApiImporter.CloneAuth(c.Auth),
        SortOrder = c.SortOrder,
        CreatedAt = c.CreatedAt,
        UpdatedAt = c.UpdatedAt,
        Source = c.Source is null ? null : JsonSerializer.Deserialize(JsonSerializer.Serialize(c.Source, CoreJson.Default.CollectionSource), CoreJson.Default.CollectionSource),
    };

    private static CollectionItem CloneItem(CollectionItem i) => new()
    {
        Id = i.Id,
        CollectionId = i.CollectionId,
        ParentId = i.ParentId,
        Kind = i.Kind,
        Name = i.Name,
        SortOrder = i.SortOrder,
        Request = i.Request?.Clone(),
        Source = i.Source is null ? null : CloneSource(i.Source),
        CreatedAt = i.CreatedAt,
        UpdatedAt = i.UpdatedAt,
    };
}
