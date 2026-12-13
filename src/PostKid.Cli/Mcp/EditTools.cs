using System.ComponentModel;
using ModelContextProtocol.Server;
using PostKid.Core.Http;
using PostKid.Core.Interop;
using PostKid.Core.Models;

namespace PostKid.Cli.Mcp;

/// <summary>Tools that change the workspace. Not registered when the server runs with --read-only.</summary>
[McpServerToolType]
internal static class EditTools
{
    // ───────────── Collections, folders, requests ─────────────

    [McpServerTool(Name = "create_collection", Title = "Create collection", Destructive = false, OpenWorld = false)]
    [Description("Creates an empty collection, optionally with collection variables (e.g. baseUrl) and auth shared by its requests.")]
    public static async Task<string> CreateCollection(
        WorkspaceHost host,
        [Description("Collection name.")] string name,
        [Description("Optional description.")] string? description = null,
        [Description("Collection variables, e.g. {\"baseUrl\": \"https://api.example.com\"}.")] Dictionary<string, string>? variables = null,
        [Description("Collection auth type: none (default), bearer, basic, apikey. Requests with auth \"inherit\" use it.")] string? authType = null,
        [Description("Bearer token or API key value.")] string? authToken = null,
        [Description("Basic auth user name.")] string? authUsername = null,
        [Description("Basic auth password.")] string? authPassword = null,
        [Description("API key header / query parameter name.")] string? apiKeyName = null,
        [Description("API key location: header (default) or query.")] string? apiKeyIn = null,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        if (string.IsNullOrWhiteSpace(name))
            throw new CliException("A collection name is required.");
        var collections = await host.Workspace.GetCollectionsAsync(ct);
        var collection = new Collection
        {
            Name = name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description,
            Variables = variables?.Select(kv => new KeyValueEntry(kv.Key, kv.Value)).ToList() ?? [],
            SortOrder = collections.Count == 0 ? 0 : collections.Max(c => c.SortOrder) + 1,
        };
        if (authType is not null)
        {
            collection.Auth = new RequestInput
            {
                AuthType = authType, AuthToken = authToken, AuthUsername = authUsername, AuthPassword = authPassword,
                ApiKeyName = apiKeyName, ApiKeyValue = authToken, ApiKeyIn = apiKeyIn,
            }.ApplyTo().Auth;
            if (collection.Auth.Type == AuthType.Inherit)
                collection.Auth = new AuthConfig { Type = AuthType.None };
        }
        await host.Workspace.SaveCollectionAsync(collection, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { created = true, id = collection.Id, name = collection.Name });
    }

    [McpServerTool(Name = "create_folder", Title = "Create folder", Destructive = false, OpenWorld = false)]
    [Description("Creates a folder in a collection (nested folders allowed). Missing parent folders in the path are created too.")]
    public static async Task<string> CreateFolder(
        WorkspaceHost host,
        [Description("Collection id or name.")] string collection,
        [Description("Folder path inside the collection, e.g. \"Users\" or \"Users/Admin\".")] string path,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        var col = await host.GetCollectionAsync(collection, ct);
        var folderId = await EnsureFolderAsync(host, col, path, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { id = folderId, collectionId = col.Id, path = path.Trim('/') });
    }

    [McpServerTool(Name = "save_request", Title = "Save request", Destructive = false, OpenWorld = false)]
    [Description("Creates a saved request in a collection, or updates one when `request` is given (only the fields you pass change). Use {{variables}} in the URL/headers/body to keep it reusable. Returns the saved request.")]
    public static async Task<string> SaveRequest(
        WorkspaceHost host,
        [Description("Existing request to update (id or \"Collection/Folder/Name\"). Omit to create a new request.")] string? request = null,
        [Description("Collection id or name (required when creating).")] string? collection = null,
        [Description("Request name (required when creating; renames when updating).")] string? name = null,
        [Description("Folder path or id inside the collection (created if missing). \"/\" = collection root. When updating, moves the request.")] string? folder = null,
        [Description("HTTP method (default GET when creating).")] string? method = null,
        [Description("URL; may contain {{variables}} and a query string.")] string? url = null,
        [Description("Headers to set (replaces headers with the same name).")] Dictionary<string, string>? headers = null,
        [Description("Query parameters to set.")] Dictionary<string, string>? query = null,
        [Description("Raw body text, or a file path for bodyType \"binary\".")] string? body = null,
        [Description("Body type: " + RequestInput.BodyTypes + ".")] string? bodyType = null,
        [Description("Fields for urlencoded / formdata bodies (formdata: value starting with @ = file path).")] Dictionary<string, string>? formFields = null,
        [Description("Auth type: " + RequestInput.AuthTypes + " (default inherit = use the collection's auth).")] string? authType = null,
        [Description("Bearer token (or API key value).")] string? authToken = null,
        [Description("Basic auth user name.")] string? authUsername = null,
        [Description("Basic auth password.")] string? authPassword = null,
        [Description("API key name.")] string? apiKeyName = null,
        [Description("API key value.")] string? apiKeyValue = null,
        [Description("API key location: header or query.")] string? apiKeyIn = null,
        [Description("Notes shown with the request (empty string clears them).")] string? description = null,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        var input = new RequestInput
        {
            Method = method, Url = url, Headers = headers, Query = query, Body = body, BodyType = bodyType, FormFields = formFields,
            AuthType = authType, AuthToken = authToken, AuthUsername = authUsername, AuthPassword = authPassword,
            ApiKeyName = apiKeyName, ApiKeyValue = apiKeyValue, ApiKeyIn = apiKeyIn, Description = description,
        };

        CollectionItem item;
        Collection col;
        if (request is not null)
        {
            (item, col, _) = await host.GetItemAsync(request, ItemKind.Request, ct);
            item.Request = input.ApplyTo(item.Request);
            if (!string.IsNullOrWhiteSpace(name))
                item.Name = name.Trim();
            if (folder is not null)
            {
                var parentId = await ResolveFolderAsync(host, col, folder, ct);
                if (parentId != item.ParentId)
                {
                    item.ParentId = parentId;
                    item.SortOrder = await host.Workspace.NextSortOrderAsync(col.Id, parentId, ct);
                }
            }
        }
        else
        {
            if (collection is null)
                throw new CliException("Pass `collection` to create a request (or `request` to update one).");
            if (string.IsNullOrWhiteSpace(name))
                throw new CliException("Pass a `name` for the new request.");
            if (string.IsNullOrWhiteSpace(url))
                throw new CliException("Pass a `url` for the new request.");
            col = await host.GetCollectionAsync(collection, ct);
            var parentId = folder is null ? null : await ResolveFolderAsync(host, col, folder, ct);
            item = new CollectionItem
            {
                CollectionId = col.Id,
                ParentId = parentId,
                Kind = ItemKind.Request,
                Name = name.Trim(),
                Request = input.ApplyTo(),
                SortOrder = await host.Workspace.NextSortOrderAsync(col.Id, parentId, ct),
            };
        }

        await host.Workspace.SaveItemAsync(item, ct);
        var paths = new ItemPaths(col, await host.Workspace.GetItemsAsync(col.Id, ct));
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(Output.RequestDetail(item, paths));
    }

    [McpServerTool(Name = "delete_item", Title = "Delete request or folder", Destructive = true, OpenWorld = false)]
    [Description("Deletes a saved request, or a folder together with everything inside it. Cannot be undone.")]
    public static async Task<string> DeleteItem(
        WorkspaceHost host,
        [Description("Request or folder id, or its path \"Collection/Folder/Name\".")] string item,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        var (found, _, paths) = await host.GetItemAsync(item, null, ct);
        var descendants = CountDescendants(paths, found.Id);
        await host.Workspace.DeleteItemAsync(found.Id, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { deleted = paths.FullPath(found), kind = found.Kind == ItemKind.Folder ? "folder" : "request", alsoDeleted = descendants });
    }

    [McpServerTool(Name = "delete_collection", Title = "Delete collection", Destructive = true, OpenWorld = false)]
    [Description("Deletes a whole collection with all its folders and requests. Cannot be undone. `confirmName` must repeat the collection name exactly.")]
    public static async Task<string> DeleteCollection(
        WorkspaceHost host,
        [Description("Collection id or name.")] string collection,
        [Description("The collection's exact name, as confirmation.")] string confirmName,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        var col = await host.GetCollectionAsync(collection, ct);
        if (!string.Equals(col.Name, confirmName?.Trim(), StringComparison.Ordinal))
            throw new CliException($"confirmName must be exactly \"{col.Name}\".");
        var count = (await host.Workspace.GetItemsAsync(col.Id, ct)).Count;
        await host.Workspace.DeleteCollectionAsync(col.Id, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { deleted = col.Name, id = col.Id, itemsDeleted = count });
    }

    // ───────────── Variables and environments ─────────────

    [McpServerTool(Name = "set_variable", Title = "Set variable", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Sets (or removes) a variable in an environment, in Globals, or in a collection. Give exactly one of `environment` or `collection`.")]
    public static async Task<string> SetVariable(
        WorkspaceHost host,
        [Description("Variable name.")] string key,
        [Description("Value (ignored when remove is true).")] string? value = null,
        [Description("Environment id or name, or \"globals\".")] string? environment = null,
        [Description("Collection id or name (for a collection variable).")] string? collection = null,
        [Description("Store the variable disabled (kept but not used).")] bool disabled = false,
        [Description("Remove the variable instead of setting it.")] bool remove = false,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        if (string.IsNullOrWhiteSpace(key))
            throw new CliException("A variable name is required.");
        if ((environment is null) == (collection is null))
            throw new CliException("Give exactly one of `environment` (or \"globals\") and `collection`.");
        key = key.Trim();

        if (environment is not null)
        {
            var env = await host.GetEnvironmentAsync(environment, ct);
            Apply(env.Variables);
            await host.Workspace.SaveEnvironmentAsync(env, ct);
            await host.NotifyChangedAsync(ct);
            return Output.ToJson(new { scope = env.IsGlobal ? "globals" : "environment", environment = env.Name, key, removed = remove ? true : (bool?)null });
        }

        var col = await host.GetCollectionAsync(collection!, ct);
        Apply(col.Variables);
        await host.Workspace.SaveCollectionAsync(col, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { scope = "collection", collection = col.Name, key, removed = remove ? true : (bool?)null });

        void Apply(List<KeyValueEntry> list)
        {
            var existing = list.FindIndex(v => v.Key.Trim() == key);
            if (remove)
            {
                if (existing < 0)
                    throw new CliException($"There is no variable \"{key}\" to remove.");
                list.RemoveAt(existing);
                return;
            }
            var entry = new KeyValueEntry(key, value ?? "", !disabled);
            if (existing >= 0)
            {
                entry.Description = list[existing].Description;
                list[existing] = entry;
            }
            else
            {
                list.Add(entry);
            }
        }
    }

    [McpServerTool(Name = "create_environment", Title = "Create environment", Destructive = false, OpenWorld = false)]
    [Description("Creates an environment with optional variables, and can make it the active one.")]
    public static async Task<string> CreateEnvironment(
        WorkspaceHost host,
        [Description("Environment name, e.g. \"Staging\".")] string name,
        [Description("Variables, e.g. {\"baseUrl\": \"https://staging.example.com\", \"token\": \"...\"}.")] Dictionary<string, string>? variables = null,
        [Description("Make it the active environment.")] bool activate = false,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        if (string.IsNullOrWhiteSpace(name))
            throw new CliException("An environment name is required.");
        var envs = await host.Workspace.GetEnvironmentsAsync(false, ct);
        var env = new EnvironmentModel
        {
            Name = name.Trim(),
            Variables = variables?.Select(kv => new KeyValueEntry(kv.Key, kv.Value)).ToList() ?? [],
            SortOrder = envs.Count == 0 ? 0 : envs.Max(e => e.SortOrder) + 1,
        };
        await host.Workspace.SaveEnvironmentAsync(env, ct);
        if (activate)
        {
            var settings = await host.GetSettingsAsync(ct);
            settings.ActiveEnvironmentId = env.Id;
            await host.Workspace.SaveSettingsAsync(settings, ct);
        }
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { created = true, id = env.Id, name = env.Name, active = activate });
    }

    [McpServerTool(Name = "delete_environment", Title = "Delete environment", Destructive = true, OpenWorld = false)]
    [Description("Deletes an environment and its variables (Globals cannot be deleted). Cannot be undone.")]
    public static async Task<string> DeleteEnvironment(
        WorkspaceHost host,
        [Description("Environment id or name.")] string environment,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        var env = await host.GetEnvironmentAsync(environment, ct);
        if (env.IsGlobal)
            throw new CliException("Globals cannot be deleted (use set_variable with remove=true to clear variables).");
        await host.Workspace.DeleteEnvironmentAsync(env.Id, ct);
        var settings = await host.GetSettingsAsync(ct);
        if (settings.ActiveEnvironmentId == env.Id)
        {
            settings.ActiveEnvironmentId = null;
            await host.Workspace.SaveSettingsAsync(settings, ct);
        }
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { deleted = env.Name, id = env.Id });
    }

    [McpServerTool(Name = "set_active_environment", Title = "Set active environment", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Chooses the environment whose variables are used by default (also in the desktop app). \"none\" clears it.")]
    public static async Task<string> SetActiveEnvironment(
        WorkspaceHost host,
        [Description("Environment id or name, or \"none\".")] string environment,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        var settings = await host.GetSettingsAsync(ct);
        EnvironmentModel? env = null;
        if (!string.IsNullOrWhiteSpace(environment) && !string.Equals(environment.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            env = await host.GetEnvironmentAsync(environment, ct);
            if (env.IsGlobal)
                throw new CliException("Globals always apply; pick a regular environment or \"none\".");
        }
        settings.ActiveEnvironmentId = env?.Id;
        await host.Workspace.SaveSettingsAsync(settings, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new { activeEnvironment = env is null ? null : new { id = env.Id, name = env.Name } });
    }

    // ───────────── Import / sync ─────────────

    [McpServerTool(Name = "import_openapi", Title = "Import OpenAPI", Destructive = false, OpenWorld = true)]
    [Description("Creates a collection from an OpenAPI 3.x / Swagger 2.0 JSON document (URL or local file): one folder per tag, one request per operation, {{baseUrl}} and auth set up. The collection stays linked so sync_openapi can update it later.")]
    public static async Task<string> ImportOpenApi(
        WorkspaceHost host,
        [Description("URL or local file path of the OpenAPI / Swagger JSON document.")] string location,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        location = WorkspaceRunner.NormalizeLocation(location);
        var settings = await host.GetSettingsAsync(ct);
        var text = await FetchAsync(host, settings, location, ct);
        var imported = ParseOpenApi(text, location);
        var collections = await host.Workspace.GetCollectionsAsync(ct);
        imported.Collection.SortOrder = collections.Count == 0 ? 0 : collections.Max(c => c.SortOrder) + 1;
        await host.Workspace.SaveCollectionTreeAsync(imported.Collection, imported.Items, ct);
        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new
        {
            created = true,
            id = imported.Collection.Id,
            name = imported.Collection.Name,
            requests = imported.Items.Count(i => i.Kind == ItemKind.Request),
            folders = imported.Items.Count(i => i.Kind == ItemKind.Folder),
            variables = Output.Variables(imported.Collection.Variables),
        });
    }

    [McpServerTool(Name = "sync_openapi", Title = "Update collection from OpenAPI", Destructive = true, OpenWorld = true)]
    [Description("Re-downloads the OpenAPI document a collection was imported from and merges it in: new endpoints are added, changed ones updated, while every field edited locally is kept. Set dryRun to preview.")]
    public static async Task<string> SyncOpenApi(
        WorkspaceHost host,
        [Description("Collection id or name (must have been imported from OpenAPI).")] string collection,
        [Description("Delete endpoints that no longer exist in the definition (only ones without local edits). When false they are kept as regular requests.")] bool deleteRemoved = false,
        [Description("Only report what would change.")] bool dryRun = false,
        CancellationToken ct = default)
    {
        if (!dryRun)
            host.EnsureWritable();
        var col = await host.GetCollectionAsync(collection, ct);
        if (col.Source is not { Kind: CollectionSource.OpenApiKind } source || string.IsNullOrWhiteSpace(source.Url))
            throw new CliException($"\"{col.Name}\" was not imported from an OpenAPI document, so there is nothing to update it from.");

        var settings = await host.GetSettingsAsync(ct);
        var text = await FetchAsync(host, settings, source.Url, ct);
        var incoming = ParseOpenApi(text, source.Url);
        var items = await host.Workspace.GetItemsAsync(col.Id, ct);
        var result = CollectionSync.Merge(col, items, incoming, deleteRemoved);
        if (!dryRun)
            await host.Workspace.ApplyCollectionChangesAsync(result.Collection, result.Upserts, result.Deletes, ct);

        await host.NotifyChangedAsync(ct);
        return Output.ToJson(new
        {
            collection = col.Name,
            source = source.Url,
            previousVersion = source.SpecVersion,
            newVersion = result.Collection.Source?.SpecVersion,
            applied = !dryRun,
            upToDate = !result.HasChanges,
            added = result.Added,
            updated = result.Updated,
            removed = result.Removed,
            keptButUnlinked = result.Kept,
            localEditsKept = result.Conflicts,
            removableWithDeleteRemoved = deleteRemoved ? (int?)null : result.RemovableCount,
        });
    }

    [McpServerTool(Name = "import_postman", Title = "Import Postman file", Destructive = false, OpenWorld = false)]
    [Description("Imports a Postman v2.0/v2.1 collection or environment JSON file from disk.")]
    public static async Task<string> ImportPostman(
        WorkspaceHost host,
        [Description("Path of the Postman collection or environment .json file.")] string filePath,
        CancellationToken ct = default)
    {
        host.EnsureWritable();
        if (!File.Exists(filePath))
            throw new CliException($"File not found: {filePath}");
        var json = await File.ReadAllTextAsync(filePath, ct);
        try
        {
            if (PostmanImporter.LooksLikeEnvironment(json))
            {
                var env = PostmanImporter.ImportEnvironment(json);
                await host.Workspace.SaveEnvironmentAsync(env, ct);
                await host.NotifyChangedAsync(ct);
                return Output.ToJson(new { imported = "environment", id = env.Id, name = env.Name, variables = env.Variables.Count });
            }
            var imported = PostmanImporter.ImportCollection(json);
            var collections = await host.Workspace.GetCollectionsAsync(ct);
            imported.Collection.SortOrder = collections.Count == 0 ? 0 : collections.Max(c => c.SortOrder) + 1;
            await host.Workspace.SaveCollectionTreeAsync(imported.Collection, imported.Items, ct);
            await host.NotifyChangedAsync(ct);
            return Output.ToJson(new
            {
                imported = "collection",
                id = imported.Collection.Id,
                name = imported.Collection.Name,
                requests = imported.Items.Count(i => i.Kind == ItemKind.Request),
                folders = imported.Items.Count(i => i.Kind == ItemKind.Folder),
            });
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
        {
            throw new CliException($"Not a Postman collection or environment: {ex.Message}");
        }
    }

    // ───────────── Helpers ─────────────

    private static async Task<string> FetchAsync(WorkspaceHost host, AppSettings settings, string location, CancellationToken ct)
    {
        try
        {
            return await host.Runner.FetchTextAsync(settings, location, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException)
        {
            throw new CliException($"Could not read {location}: {ex.Message}");
        }
    }

    private static ImportedCollection ParseOpenApi(string text, string location)
    {
        try
        {
            return OpenApiImporter.Import(text, location);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
        {
            throw new CliException($"Not a usable OpenAPI document: {ex.Message}");
        }
    }

    /// <summary>Folder id for a folder id or path ("/" or "" = root); missing path segments are created.</summary>
    private static async Task<string?> ResolveFolderAsync(WorkspaceHost host, Collection col, string folder, CancellationToken ct)
    {
        var trimmed = folder.Trim();
        if (trimmed is "" or "/")
            return null;
        if (await host.Workspace.GetItemAsync(trimmed, ct) is { } byId)
        {
            if (byId.CollectionId != col.Id || byId.Kind != ItemKind.Folder)
                throw new CliException($"\"{trimmed}\" is not a folder of \"{col.Name}\".");
            return byId.Id;
        }
        return await EnsureFolderAsync(host, col, trimmed, ct);
    }

    private static async Task<string> EnsureFolderAsync(WorkspaceHost host, Collection col, string path, CancellationToken ct)
    {
        var segments = path.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new CliException("A folder path is required.");
        var items = await host.Workspace.GetItemsAsync(col.Id, ct);
        string? parentId = null;
        foreach (var segment in segments)
        {
            var existing = items.FirstOrDefault(i => i.Kind == ItemKind.Folder && i.ParentId == parentId
                                                     && string.Equals(i.Name, segment, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                existing = new CollectionItem
                {
                    CollectionId = col.Id,
                    ParentId = parentId,
                    Kind = ItemKind.Folder,
                    Name = segment,
                    SortOrder = await host.Workspace.NextSortOrderAsync(col.Id, parentId, ct),
                };
                await host.Workspace.SaveItemAsync(existing, ct);
                items.Add(existing);
            }
            parentId = existing.Id;
        }
        return parentId!;
    }

    private static int CountDescendants(ItemPaths paths, string id)
    {
        var count = 0;
        foreach (var child in paths.ChildrenOf(id))
            count += 1 + CountDescendants(paths, child.Id);
        return count;
    }
}
