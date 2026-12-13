using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Data.Sqlite;
using PostKid.Core.Models;

namespace PostKid.Core.Storage;

/// <summary>
/// A PostKid workspace: one self-contained SQLite file holding collections, requests,
/// environments, history and settings. The file can live anywhere the user wants
/// (a synced folder, a USB stick, a repo...). Rollback-journal mode is used instead of
/// WAL so the workspace stays a single file between operations.
/// </summary>
public sealed partial class Workspace
{
    public const string FileExtension = ".postkid";
    public const int SchemaVersion = 2;

    private readonly string _connectionString;

    public string FilePath { get; }

    private Workspace(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true,
        }.ToString();
    }

    /// <summary>Opens (and creates / migrates if needed) the workspace at <paramref name="filePath"/>.</summary>
    public static async Task<Workspace> OpenAsync(string filePath, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var ws = new Workspace(filePath);
        await ws.MigrateAsync(ct).ConfigureAwait(false);
        return ws;
    }

    /// <summary>Releases pooled connections so the file can be moved, copied or deleted.</summary>
    public void Close()
    {
        using var c = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(c);
    }

    /// <summary>Writes a consistent, compacted copy of the workspace to <paramref name="destinationPath"/>.</summary>
    public async Task BackupToAsync(string destinationPath, CancellationToken ct = default)
    {
        destinationPath = Path.GetFullPath(destinationPath);
        if (string.Equals(destinationPath, FilePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The destination is the current workspace file.");
        if (File.Exists(destinationPath))
            File.Delete(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "VACUUM INTO $path";
        cmd.Parameters.AddWithValue("$path", destinationPath);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        var c = new SqliteConnection(_connectionString);
        await c.OpenAsync(ct).ConfigureAwait(false);
        return c;
    }

    private async Task MigrateAsync(CancellationToken ct)
    {
        await using var c = await OpenConnectionAsync(ct).ConfigureAwait(false);

        await ExecAsync(c, "PRAGMA journal_mode=DELETE;", ct).ConfigureAwait(false);
        await ExecAsync(c, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);", ct).ConfigureAwait(false);

        var current = 0;
        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT value FROM meta WHERE key = 'schema_version'";
            if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is string s)
                current = int.Parse(s, CultureInfo.InvariantCulture);
        }

        if (current > SchemaVersion)
            throw new InvalidOperationException($"This workspace was created by a newer PostKid (schema {current}). Please update the app.");

        if (current < 1)
        {
            await using var tx = c.BeginTransaction();
            await ExecAsync(c, Schema.V1, ct, tx).ConfigureAwait(false);
            await ExecAsync(c, "INSERT OR REPLACE INTO meta(key, value) VALUES ('schema_version', '1'), ('created_with', 'PostKid');", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        if (current < 2)
        {
            // v2: link collections/items to an external definition (OpenAPI import + re-sync).
            await using var tx = c.BeginTransaction();
            await ExecAsync(c, Schema.V2, ct, tx).ConfigureAwait(false);
            await ExecAsync(c, "INSERT OR REPLACE INTO meta(key, value) VALUES ('schema_version', '2');", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        // Future migrations: if (current < 3) { ... }

        await EnsureGlobalsAsync(c, ct).ConfigureAwait(false);
    }

    private static async Task EnsureGlobalsAsync(SqliteConnection c, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO environments(id, name, variables, is_global, sort_order, created_at, updated_at)
            SELECT 'globals', 'Globals', '[]', 1, -1, $now, $now
            WHERE NOT EXISTS (SELECT 1 FROM environments WHERE is_global = 1);
            """;
        cmd.Parameters.AddWithValue("$now", Iso(DateTimeOffset.UtcNow));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static async Task ExecAsync(SqliteConnection c, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseIso(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    internal static string ToJson<T>(T value, JsonTypeInfo<T> info) => JsonSerializer.Serialize(value, info);

    internal static T FromJson<T>(string? json, JsonTypeInfo<T> info, Func<T> fallback)
    {
        if (string.IsNullOrWhiteSpace(json))
            return fallback();
        try
        {
            return JsonSerializer.Deserialize(json, info) ?? fallback();
        }
        catch (JsonException)
        {
            return fallback();
        }
    }
}

internal static class Schema
{
    public const string V1 = """
        CREATE TABLE settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE collections (
            id          TEXT PRIMARY KEY,
            name        TEXT NOT NULL,
            description TEXT,
            variables   TEXT NOT NULL DEFAULT '[]',
            auth        TEXT,
            sort_order  INTEGER NOT NULL DEFAULT 0,
            created_at  TEXT NOT NULL,
            updated_at  TEXT NOT NULL
        );

        CREATE TABLE items (
            id            TEXT PRIMARY KEY,
            collection_id TEXT NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
            parent_id     TEXT REFERENCES items(id) ON DELETE CASCADE,
            kind          INTEGER NOT NULL,
            name          TEXT NOT NULL,
            sort_order    INTEGER NOT NULL DEFAULT 0,
            request       TEXT,
            created_at    TEXT NOT NULL,
            updated_at    TEXT NOT NULL
        );
        CREATE INDEX ix_items_collection ON items(collection_id);
        CREATE INDEX ix_items_parent ON items(parent_id);

        CREATE TABLE environments (
            id         TEXT PRIMARY KEY,
            name       TEXT NOT NULL,
            variables  TEXT NOT NULL DEFAULT '[]',
            is_global  INTEGER NOT NULL DEFAULT 0,
            sort_order INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE history (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            executed_at        TEXT NOT NULL,
            method             TEXT NOT NULL,
            url                TEXT NOT NULL,
            request            TEXT NOT NULL,
            source_item_id     TEXT,
            collection_id      TEXT,
            status_code        INTEGER,
            reason             TEXT,
            duration_ms        REAL NOT NULL DEFAULT 0,
            size_bytes         INTEGER NOT NULL DEFAULT 0,
            response_headers   TEXT,
            response_body      BLOB,
            response_truncated INTEGER NOT NULL DEFAULT 0,
            error              TEXT
        );
        CREATE INDEX ix_history_executed ON history(executed_at DESC);
        """;

    public const string V2 = """
        ALTER TABLE collections ADD COLUMN source TEXT;
        ALTER TABLE items ADD COLUMN source TEXT;
        """;
}
