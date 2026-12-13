using Microsoft.Data.Sqlite;
using PostKid.Core.Models;

namespace PostKid.Core.Storage;

public sealed partial class Workspace
{
    // ───────────────────────────── Settings ─────────────────────────────

    private const string AppSettingsKey = "app";

    public async Task<AppSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        var json = await GetSettingAsync(AppSettingsKey, ct).ConfigureAwait(false);
        return FromJson(json, CoreJson.Default.AppSettings, () => new AppSettings());
    }

    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) =>
        SetSettingAsync(AppSettingsKey, ToJson(settings, CoreJson.Default.AppSettings), ct);

    public async Task<string?> GetSettingAsync(string key, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ────────────────────────── External changes ─────────────────────────

    /// <summary>
    /// Settings key bumped by other processes (the <c>postkid</c> CLI / MCP server) after they change the
    /// workspace, so a running desktop app knows to reload. The app itself never writes it.
    /// </summary>
    public const string ExternalChangeKey = "external.change";

    public Task MarkExternalChangeAsync(CancellationToken ct = default) =>
        SetSettingAsync(ExternalChangeKey, Guid.NewGuid().ToString("N"), ct);

    public Task<string?> GetExternalChangeAsync(CancellationToken ct = default) => GetSettingAsync(ExternalChangeKey, ct);

    // ──────────────────────────── Collections ───────────────────────────

    public async Task<List<Collection>> GetCollectionsAsync(CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, description, variables, auth, sort_order, created_at, updated_at, source FROM collections ORDER BY sort_order, name COLLATE NOCASE";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<Collection>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadCollection(r));
        return list;
    }

    public async Task<Collection?> GetCollectionAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, description, variables, auth, sort_order, created_at, updated_at, source FROM collections WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadCollection(r) : null;
    }

    private static Collection ReadCollection(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Description = r.IsDBNull(2) ? null : r.GetString(2),
        Variables = FromJson(r.GetString(3), CoreJson.Default.ListKeyValueEntry, () => []),
        Auth = FromJson(r.IsDBNull(4) ? null : r.GetString(4), CoreJson.Default.AuthConfig, () => new AuthConfig { Type = AuthType.None }),
        SortOrder = r.GetInt32(5),
        CreatedAt = ParseIso(r.GetString(6)),
        UpdatedAt = ParseIso(r.GetString(7)),
        Source = r.IsDBNull(8) ? null : FromJson<CollectionSource?>(r.GetString(8), CoreJson.Default.CollectionSource, () => null),
    };

    public async Task SaveCollectionAsync(Collection collection, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await SaveCollectionAsync(c, null, collection, ct).ConfigureAwait(false);
    }

    private static async Task SaveCollectionAsync(SqliteConnection c, SqliteTransaction? tx, Collection collection, CancellationToken ct)
    {
        collection.UpdatedAt = DateTimeOffset.UtcNow;
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO collections(id, name, description, variables, auth, sort_order, created_at, updated_at, source)
            VALUES ($id, $name, $description, $variables, $auth, $sort, $created, $updated, $source)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name, description = excluded.description, variables = excluded.variables,
                auth = excluded.auth, sort_order = excluded.sort_order, updated_at = excluded.updated_at, source = excluded.source
            """;
        cmd.Parameters.AddWithValue("$source", collection.Source is null ? DBNull.Value : ToJson(collection.Source, CoreJson.Default.CollectionSource));
        cmd.Parameters.AddWithValue("$id", collection.Id);
        cmd.Parameters.AddWithValue("$name", collection.Name);
        cmd.Parameters.AddWithValue("$description", (object?)collection.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$variables", ToJson(collection.Variables, CoreJson.Default.ListKeyValueEntry));
        cmd.Parameters.AddWithValue("$auth", ToJson(collection.Auth, CoreJson.Default.AuthConfig));
        cmd.Parameters.AddWithValue("$sort", collection.SortOrder);
        cmd.Parameters.AddWithValue("$created", Iso(collection.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(collection.UpdatedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteCollectionAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM collections WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Saves a collection and its whole item tree in one transaction (used by importers and duplicate).</summary>
    public async Task SaveCollectionTreeAsync(Collection collection, IEnumerable<CollectionItem> items, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = c.BeginTransaction();
        await SaveCollectionAsync(c, tx, collection, ct).ConfigureAwait(false);
        foreach (var item in items)
            await SaveItemAsync(c, tx, item, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies a batch of changes to one collection atomically: saves the collection, upserts
    /// <paramref name="upserts"/> (parents before children) and deletes <paramref name="deleteIds"/>.
    /// </summary>
    public async Task ApplyCollectionChangesAsync(Collection collection, IEnumerable<CollectionItem> upserts, IEnumerable<string> deleteIds, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = c.BeginTransaction();
        await SaveCollectionAsync(c, tx, collection, ct).ConfigureAwait(false);
        foreach (var item in upserts)
            await SaveItemAsync(c, tx, item, ct).ConfigureAwait(false);
        foreach (var id in deleteIds)
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM items WHERE id = $id AND collection_id = $cid";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$cid", collection.Id);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // ─────────────────────── Items (folders/requests) ───────────────────

    public async Task<List<CollectionItem>> GetItemsAsync(string? collectionId = null, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, collection_id, parent_id, kind, name, sort_order, request, created_at, updated_at, source FROM items"
            + (collectionId is null ? "" : " WHERE collection_id = $cid")
            + " ORDER BY sort_order, name COLLATE NOCASE";
        if (collectionId is not null)
            cmd.Parameters.AddWithValue("$cid", collectionId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<CollectionItem>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadItem(r));
        return list;
    }

    public async Task<CollectionItem?> GetItemAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, collection_id, parent_id, kind, name, sort_order, request, created_at, updated_at, source FROM items WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadItem(r) : null;
    }

    private static CollectionItem ReadItem(SqliteDataReader r)
    {
        var kind = (ItemKind)r.GetInt32(3);
        return new CollectionItem
        {
            Id = r.GetString(0),
            CollectionId = r.GetString(1),
            ParentId = r.IsDBNull(2) ? null : r.GetString(2),
            Kind = kind,
            Name = r.GetString(4),
            SortOrder = r.GetInt32(5),
            Request = kind == ItemKind.Request
                ? FromJson(r.IsDBNull(6) ? null : r.GetString(6), CoreJson.Default.RequestDefinition, () => new RequestDefinition())
                : null,
            CreatedAt = ParseIso(r.GetString(7)),
            UpdatedAt = ParseIso(r.GetString(8)),
            Source = r.IsDBNull(9) ? null : FromJson<ItemSource?>(r.GetString(9), CoreJson.Default.ItemSource, () => null),
        };
    }

    public async Task SaveItemAsync(CollectionItem item, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await SaveItemAsync(c, null, item, ct).ConfigureAwait(false);
    }

    private static async Task SaveItemAsync(SqliteConnection c, SqliteTransaction? tx, CollectionItem item, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(item.CollectionId))
            throw new ArgumentException("Item must belong to a collection.", nameof(item));
        item.UpdatedAt = DateTimeOffset.UtcNow;
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO items(id, collection_id, parent_id, kind, name, sort_order, request, created_at, updated_at, source)
            VALUES ($id, $cid, $pid, $kind, $name, $sort, $request, $created, $updated, $source)
            ON CONFLICT(id) DO UPDATE SET
                collection_id = excluded.collection_id, parent_id = excluded.parent_id, kind = excluded.kind,
                name = excluded.name, sort_order = excluded.sort_order, request = excluded.request, updated_at = excluded.updated_at,
                source = excluded.source
            """;
        cmd.Parameters.AddWithValue("$source", item.Source is null ? DBNull.Value : ToJson(item.Source, CoreJson.Default.ItemSource));
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$cid", item.CollectionId);
        cmd.Parameters.AddWithValue("$pid", (object?)item.ParentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$kind", (int)item.Kind);
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$sort", item.SortOrder);
        cmd.Parameters.AddWithValue("$request", item.Request is null ? DBNull.Value : ToJson(item.Request, CoreJson.Default.RequestDefinition));
        cmd.Parameters.AddWithValue("$created", Iso(item.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(item.UpdatedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Deletes an item; folders take their children with them (ON DELETE CASCADE).</summary>
    public async Task DeleteItemAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM items WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> NextSortOrderAsync(string collectionId, string? parentId, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM items WHERE collection_id = $cid AND parent_id IS $pid";
        cmd.Parameters.AddWithValue("$cid", collectionId);
        cmd.Parameters.AddWithValue("$pid", (object?)parentId ?? DBNull.Value);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    // ──────────────────────────── Environments ──────────────────────────

    public async Task<List<EnvironmentModel>> GetEnvironmentsAsync(bool includeGlobals = true, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, variables, is_global, sort_order, created_at, updated_at FROM environments"
            + (includeGlobals ? "" : " WHERE is_global = 0")
            + " ORDER BY is_global DESC, sort_order, name COLLATE NOCASE";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<EnvironmentModel>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadEnvironment(r));
        return list;
    }

    public async Task<EnvironmentModel?> GetEnvironmentAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, name, variables, is_global, sort_order, created_at, updated_at FROM environments WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadEnvironment(r) : null;
    }

    public async Task<EnvironmentModel> GetGlobalsAsync(CancellationToken ct = default)
    {
        var all = await GetEnvironmentsAsync(true, ct).ConfigureAwait(false);
        return all.First(e => e.IsGlobal);
    }

    private static EnvironmentModel ReadEnvironment(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Variables = FromJson(r.GetString(2), CoreJson.Default.ListKeyValueEntry, () => []),
        IsGlobal = r.GetInt32(3) != 0,
        SortOrder = r.GetInt32(4),
        CreatedAt = ParseIso(r.GetString(5)),
        UpdatedAt = ParseIso(r.GetString(6)),
    };

    public async Task SaveEnvironmentAsync(EnvironmentModel env, CancellationToken ct = default)
    {
        env.UpdatedAt = DateTimeOffset.UtcNow;
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO environments(id, name, variables, is_global, sort_order, created_at, updated_at)
            VALUES ($id, $name, $variables, $global, $sort, $created, $updated)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name, variables = excluded.variables, sort_order = excluded.sort_order, updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$id", env.Id);
        cmd.Parameters.AddWithValue("$name", env.Name);
        cmd.Parameters.AddWithValue("$variables", ToJson(env.Variables, CoreJson.Default.ListKeyValueEntry));
        cmd.Parameters.AddWithValue("$global", env.IsGlobal ? 1 : 0);
        cmd.Parameters.AddWithValue("$sort", env.SortOrder);
        cmd.Parameters.AddWithValue("$created", Iso(env.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(env.UpdatedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteEnvironmentAsync(string id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM environments WHERE id = $id AND is_global = 0";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ────────────────────────────── History ─────────────────────────────

    public async Task<long> AddHistoryAsync(HistoryEntry entry, int keepLatest, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = c.BeginTransaction();
        await using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO history(executed_at, method, url, request, source_item_id, collection_id, status_code, reason,
                                    duration_ms, size_bytes, response_headers, response_body, response_truncated, error)
                VALUES ($at, $method, $url, $request, $source, $cid, $status, $reason, $duration, $size, $headers, $body, $truncated, $error);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$at", Iso(entry.ExecutedAt));
            cmd.Parameters.AddWithValue("$method", entry.Method);
            cmd.Parameters.AddWithValue("$url", entry.Url);
            cmd.Parameters.AddWithValue("$request", ToJson(entry.Request, CoreJson.Default.RequestDefinition));
            cmd.Parameters.AddWithValue("$source", (object?)entry.SourceItemId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cid", (object?)entry.CollectionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", (object?)entry.StatusCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reason", (object?)entry.ReasonPhrase ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$duration", entry.DurationMs);
            cmd.Parameters.AddWithValue("$size", entry.SizeBytes);
            cmd.Parameters.AddWithValue("$headers", ToJson(entry.ResponseHeaders, CoreJson.Default.ListKeyValueEntry));
            cmd.Parameters.AddWithValue("$body", (object?)entry.ResponseBody ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$truncated", entry.ResponseTruncated ? 1 : 0);
            cmd.Parameters.AddWithValue("$error", (object?)entry.Error ?? DBNull.Value);
            entry.Id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }

        if (keepLatest > 0)
        {
            await using var prune = c.CreateCommand();
            prune.Transaction = tx;
            prune.CommandText = "DELETE FROM history WHERE id NOT IN (SELECT id FROM history ORDER BY executed_at DESC, id DESC LIMIT $keep)";
            prune.Parameters.AddWithValue("$keep", keepLatest);
            await prune.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return entry.Id;
    }

    /// <summary>Lists history without response bodies (cheap); use <see cref="GetHistoryEntryAsync"/> for the full entry.</summary>
    public async Task<List<HistoryEntry>> GetHistoryAsync(int limit = 500, string? search = null, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, executed_at, method, url, source_item_id, collection_id, status_code, reason, duration_ms, size_bytes, error
            FROM history
            WHERE $search IS NULL OR url LIKE '%' || $search || '%' ESCAPE '\' OR method = UPPER($search)
            ORDER BY executed_at DESC, id DESC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$search", string.IsNullOrWhiteSpace(search) ? DBNull.Value : EscapeLike(search.Trim()));
        cmd.Parameters.AddWithValue("$limit", limit);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<HistoryEntry>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new HistoryEntry
            {
                Id = r.GetInt64(0),
                ExecutedAt = ParseIso(r.GetString(1)),
                Method = r.GetString(2),
                Url = r.GetString(3),
                SourceItemId = r.IsDBNull(4) ? null : r.GetString(4),
                CollectionId = r.IsDBNull(5) ? null : r.GetString(5),
                StatusCode = r.IsDBNull(6) ? null : r.GetInt32(6),
                ReasonPhrase = r.IsDBNull(7) ? null : r.GetString(7),
                DurationMs = r.GetDouble(8),
                SizeBytes = r.GetInt64(9),
                Error = r.IsDBNull(10) ? null : r.GetString(10),
            });
        }
        return list;
    }

    public async Task<HistoryEntry?> GetHistoryEntryAsync(long id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, executed_at, method, url, request, source_item_id, collection_id, status_code, reason,
                   duration_ms, size_bytes, response_headers, response_body, response_truncated, error
            FROM history WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new HistoryEntry
        {
            Id = r.GetInt64(0),
            ExecutedAt = ParseIso(r.GetString(1)),
            Method = r.GetString(2),
            Url = r.GetString(3),
            Request = FromJson(r.GetString(4), CoreJson.Default.RequestDefinition, () => new RequestDefinition()),
            SourceItemId = r.IsDBNull(5) ? null : r.GetString(5),
            CollectionId = r.IsDBNull(6) ? null : r.GetString(6),
            StatusCode = r.IsDBNull(7) ? null : r.GetInt32(7),
            ReasonPhrase = r.IsDBNull(8) ? null : r.GetString(8),
            DurationMs = r.GetDouble(9),
            SizeBytes = r.GetInt64(10),
            ResponseHeaders = FromJson(r.IsDBNull(11) ? null : r.GetString(11), CoreJson.Default.ListKeyValueEntry, () => []),
            ResponseBody = r.IsDBNull(12) ? null : (byte[])r.GetValue(12),
            ResponseTruncated = r.GetInt32(13) != 0,
            Error = r.IsDBNull(14) ? null : r.GetString(14),
        };
    }

    public async Task DeleteHistoryEntryAsync(long id, CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM history WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task ClearHistoryAsync(CancellationToken ct = default)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(c, "DELETE FROM history;", ct).ConfigureAwait(false);
        await ExecAsync(c, "VACUUM;", ct).ConfigureAwait(false);
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
