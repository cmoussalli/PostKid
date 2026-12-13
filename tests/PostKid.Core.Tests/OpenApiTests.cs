using Microsoft.Data.Sqlite;
using PostKid.Core.Interop;
using PostKid.Core.Models;
using PostKid.Core.Storage;

namespace PostKid.Core.Tests;

public sealed class OpenApiTests
{
    private const string PetstoreV3 = """
        {
          "openapi": "3.0.3",
          "info": { "title": "Petstore", "version": "1.0.0", "description": "Pets API" },
          "servers": [ { "url": "https://{env}.example.com/v1", "variables": { "env": { "default": "api" } } } ],
          "tags": [ { "name": "pets" }, { "name": "store" } ],
          "security": [ { "bearer": [] } ],
          "paths": {
            "/pets": {
              "get": {
                "tags": ["pets"], "summary": "List pets", "operationId": "listPets",
                "parameters": [
                  { "name": "limit", "in": "query", "required": false, "schema": { "type": "integer", "default": 20 } },
                  { "name": "status", "in": "query", "required": true, "schema": { "type": "string", "enum": ["available", "sold"] } },
                  { "name": "X-Trace", "in": "header", "schema": { "type": "string" } }
                ],
                "responses": { "200": { "description": "ok", "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/Pet" } } } } } }
              },
              "post": {
                "tags": ["pets"], "summary": "Create a pet",
                "requestBody": { "$ref": "#/components/requestBodies/PetBody" },
                "responses": { "201": { "description": "created" } }
              }
            },
            "/pets/{petId}": {
              "parameters": [ { "name": "petId", "in": "path", "required": true, "description": "The pet id", "schema": { "type": "integer" } } ],
              "get": { "tags": ["pets"], "operationId": "getPet", "responses": { "200": { "description": "ok" } } },
              "delete": { "tags": ["pets"], "summary": "Delete pet", "security": [], "responses": { "204": { "description": "gone" } } }
            },
            "/store/upload": {
              "post": {
                "tags": ["store"], "summary": "Upload",
                "security": [ { "key": [] } ],
                "requestBody": { "content": { "multipart/form-data": { "schema": { "type": "object", "required": ["file"],
                  "properties": { "file": { "type": "string", "format": "binary" }, "note": { "type": "string" } } } } } },
                "responses": { "200": { "description": "ok" } }
              }
            },
            "/health": { "get": { "summary": "Health", "responses": { "200": { "description": "ok" } } } }
          },
          "components": {
            "securitySchemes": {
              "bearer": { "type": "http", "scheme": "bearer" },
              "key": { "type": "apiKey", "in": "header", "name": "X-Api-Key" }
            },
            "requestBodies": {
              "PetBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Pet" } } } }
            },
            "schemas": {
              "Pet": {
                "type": "object", "required": ["name"],
                "properties": {
                  "id": { "type": "integer", "readOnly": true },
                  "name": { "type": "string", "example": "Rex" },
                  "born": { "type": "string", "format": "date" },
                  "tags": { "type": "array", "items": { "type": "string" } },
                  "parent": { "$ref": "#/components/schemas/Pet" }
                }
              }
            }
          }
        }
        """;

    private static CollectionItem Op(ImportedCollection c, string key) => c.Items.Single(i => i.Source?.Key == key);

    [Fact]
    public void Imports_openapi3_into_tag_folders()
    {
        Assert.True(OpenApiImporter.LooksLikeOpenApi(PetstoreV3));
        var imported = OpenApiImporter.Import(PetstoreV3, "https://example.com/openapi.json");
        var col = imported.Collection;

        Assert.Equal("Petstore", col.Name);
        Assert.Equal("https://api.example.com/v1", col.Variables.Single(v => v.Key == "baseUrl").Value);
        Assert.Equal(AuthType.Bearer, col.Auth.Type);
        Assert.Equal("{{bearerToken}}", col.Auth.BearerToken);
        Assert.Contains(col.Variables, v => v.Key == "bearerToken");
        Assert.Contains(col.Variables, v => v.Key == "key");
        Assert.Equal("https://example.com/openapi.json", col.Source!.Url);
        Assert.Equal("1.0.0", col.Source.SpecVersion);

        var folders = imported.Items.Where(i => i.Kind == ItemKind.Folder).Select(i => i.Name).ToList();
        Assert.Equal(["pets", "store"], folders);

        var list = Op(imported, "GET /pets");
        Assert.Equal("List pets", list.Name);
        Assert.Equal(imported.Items.Single(i => i.Name == "pets").Id, list.ParentId);
        Assert.Equal("{{baseUrl}}/pets?status=available", list.Request!.Url);
        Assert.False(list.Request.QueryParams.Single(p => p.Key == "limit").Enabled);
        Assert.Equal("20", list.Request.QueryParams.Single(p => p.Key == "limit").Value);
        Assert.Equal(AuthType.Inherit, list.Request.Auth.Type);
        Assert.Contains(list.Request.Headers, h => h.Key == "Accept" && h.Value == "application/json");
        Assert.Contains(list.Request.Headers, h => h.Key == "X-Trace" && !h.Enabled);

        var create = Op(imported, "POST /pets");
        Assert.Equal(BodyMode.Raw, create.Request!.Body.Mode);
        Assert.Contains("\"name\": \"Rex\"", create.Request.Body.Raw);
        Assert.Contains("\"born\": \"2024-01-01\"", create.Request.Body.Raw);
        Assert.DoesNotContain("\"id\"", create.Request.Body.Raw); // readOnly

        var get = Op(imported, "GET /pets/{petId}");
        Assert.Equal("getPet", get.Name);
        Assert.Equal("{{baseUrl}}/pets/{{petId}}", get.Request!.Url);
        Assert.Contains("petId: The pet id", get.Request.Description);

        Assert.Equal(AuthType.None, Op(imported, "DELETE /pets/{petId}").Request!.Auth.Type);

        var upload = Op(imported, "POST /store/upload").Request!;
        Assert.Equal(AuthType.ApiKey, upload.Auth.Type);
        Assert.Equal("X-Api-Key", upload.Auth.ApiKeyName);
        Assert.Equal(BodyMode.FormData, upload.Body.Mode);
        Assert.True(upload.Body.FormData.Single(f => f.Key == "file").IsFile);
        Assert.False(upload.Body.FormData.Single(f => f.Key == "note").Enabled);

        var health = Op(imported, "GET /health");
        Assert.Null(health.ParentId);
    }

    [Fact]
    public void Imports_swagger2()
    {
        const string json = """
            {
              "swagger": "2.0",
              "info": { "title": "Old API", "version": "2" },
              "host": "old.example.com", "basePath": "/api", "schemes": ["https"],
              "consumes": ["application/json"], "produces": ["application/json"],
              "securityDefinitions": { "basic": { "type": "basic" } },
              "paths": {
                "/users": {
                  "post": {
                    "summary": "Create user", "security": [ { "basic": [] } ],
                    "parameters": [ { "in": "body", "name": "body", "schema": { "$ref": "#/definitions/User" } } ]
                  }
                },
                "/find": {
                  "get": { "parameters": [ { "in": "query", "name": "status", "required": true, "type": "array",
                    "items": { "type": "string", "enum": ["available", "sold"], "default": "available" } } ] }
                },
                "/login": {
                  "post": {
                    "consumes": ["application/x-www-form-urlencoded"],
                    "parameters": [ { "in": "formData", "name": "user", "type": "string", "required": true }, { "in": "formData", "name": "pwd", "type": "string" } ]
                  }
                }
              },
              "definitions": { "User": { "type": "object", "properties": { "email": { "type": "string", "format": "email" } } } }
            }
            """;
        var imported = OpenApiImporter.Import(json, "https://old.example.com/swagger.json");
        Assert.Equal("https://old.example.com/api", imported.Collection.Variables.Single(v => v.Key == "baseUrl").Value);

        var create = Op(imported, "POST /users").Request!;
        Assert.Equal(AuthType.Basic, create.Auth.Type);
        Assert.Contains("user@example.com", create.Body.Raw);

        Assert.Equal("{{baseUrl}}/find?status=available", Op(imported, "GET /find").Request!.Url);

        var login = Op(imported, "POST /login").Request!;
        Assert.Equal(BodyMode.UrlEncoded, login.Body.Mode);
        Assert.Equal(["user", "pwd"], login.Body.UrlEncoded.Select(f => f.Key));
    }

    [Fact]
    public void Relative_server_url_resolves_against_document_url()
    {
        const string json = """{ "openapi": "3.1.0", "info": { "title": "T", "version": "1" }, "servers": [ { "url": "/api/v3" } ], "paths": {} }""";
        var imported = OpenApiImporter.Import(json, "https://petstore3.example.com/api/v3/openapi.json");
        Assert.Equal("https://petstore3.example.com/api/v3", imported.Collection.Variables[0].Value);
    }

    [Fact]
    public void Rejects_yaml_with_a_helpful_message()
    {
        var ex = Assert.Throws<FormatException>(() => OpenApiImporter.Import("openapi: 3.0.0\ninfo:\n  title: x", null));
        Assert.Contains("YAML", ex.Message);
    }

    // ───────────── Sync ─────────────

    private static string V3With(string replaceFrom, string replaceTo) => PetstoreV3.Replace(replaceFrom, replaceTo, StringComparison.Ordinal);

    [Fact]
    public void Sync_without_changes_is_a_no_op()
    {
        var first = OpenApiImporter.Import(PetstoreV3, "u");
        var again = OpenApiImporter.Import(PetstoreV3, "u");
        var result = CollectionSync.Merge(first.Collection, first.Items, again, deleteRemoved: true);
        Assert.False(result.HasChanges);
        Assert.Empty(result.Upserts);
        Assert.Empty(result.Deletes);
    }

    [Fact]
    public void Sync_adds_updates_and_removes_endpoints_and_keeps_local_edits()
    {
        var first = OpenApiImporter.Import(PetstoreV3, "u");
        var items = first.Items;

        // Local edits: a param value in "List pets", and a whole edited "Delete pet" request.
        var list = items.Single(i => i.Source?.Key == "GET /pets");
        list.Request!.QueryParams.Single(p => p.Key == "status").Value = "sold";
        list.Request.Url = "{{baseUrl}}/pets?status=sold";
        var delete = items.Single(i => i.Source?.Key == "DELETE /pets/{petId}");
        delete.Request!.Headers.Add(new KeyValueEntry("X-Mine", "1"));
        // A request the user added to the collection by hand.
        var custom = new CollectionItem { CollectionId = first.Collection.Id, Kind = ItemKind.Request, Name = "Mine", Request = new RequestDefinition { Url = "x" } };
        items.Add(custom);

        // New spec: /pets gets a new "sort" param and a new default for "limit", /health and DELETE /pets/{petId} are gone, /orders is new.
        var v2 = V3With("\"default\": 20", "\"default\": 50")
            .Replace("{ \"name\": \"X-Trace\", ", "{ \"name\": \"sort\", \"in\": \"query\", \"required\": true, \"schema\": { \"type\": \"string\", \"example\": \"name\" } }, { \"name\": \"X-Trace\", ", StringComparison.Ordinal)
            .Replace("\"delete\": { \"tags\": [\"pets\"], \"summary\": \"Delete pet\", \"security\": [], \"responses\": { \"204\": { \"description\": \"gone\" } } }", "\"x-removed\": {}", StringComparison.Ordinal)
            .Replace("\"/health\": { \"get\": { \"summary\": \"Health\", \"responses\": { \"200\": { \"description\": \"ok\" } } } }",
                     "\"/orders\": { \"get\": { \"tags\": [\"store\"], \"summary\": \"Orders\", \"responses\": { \"200\": { \"description\": \"ok\" } } } }", StringComparison.Ordinal);
        Assert.NotEqual(PetstoreV3.Length, v2.Length);
        Assert.DoesNotContain("Delete pet", v2);
        Assert.DoesNotContain("/health", v2);
        var incoming = OpenApiImporter.Import(v2, "u");

        var result = CollectionSync.Merge(first.Collection, items, incoming, deleteRemoved: true);

        Assert.Equal(["GET /orders"], result.Added);
        Assert.Contains("GET /pets", result.Updated);
        Assert.Equal(["GET /health"], result.Removed);
        Assert.Equal(["DELETE /pets/{petId}"], result.Kept);

        var merged = result.Upserts.Single(i => i.Id == list.Id).Request!;
        Assert.Equal("sold", merged.QueryParams.Single(p => p.Key == "status").Value); // local edit kept
        Assert.Equal("50", merged.QueryParams.Single(p => p.Key == "limit").Value);   // spec change applied
        Assert.Equal("name", merged.QueryParams.Single(p => p.Key == "sort").Value);  // new param added
        Assert.Equal("{{baseUrl}}/pets?status=sold&sort=name", merged.Url);
        Assert.Contains(list.Id, result.ChangedItemIds);

        var orders = result.Upserts.Single(i => i.Source?.Key == "GET /orders");
        Assert.Equal(items.Single(i => i.Name == "store").Id, orders.ParentId);

        Assert.Null(result.Upserts.Single(i => i.Id == delete.Id).Source); // kept but unlinked
        Assert.Contains(items.Single(i => i.Source?.Key == "GET /health").Id, result.Deletes);
        Assert.DoesNotContain(result.Upserts, i => i.Id == custom.Id);
        Assert.DoesNotContain(custom.Id, result.Deletes);

        // Inputs are not mutated.
        Assert.Equal("{{baseUrl}}/pets?status=sold", list.Request.Url);
    }

    [Fact]
    public void Sync_can_keep_removed_endpoints()
    {
        var first = OpenApiImporter.Import(PetstoreV3, "u");
        var incoming = OpenApiImporter.Import(V3With("\"/health\"", "\"/healthz\""), "u");
        var result = CollectionSync.Merge(first.Collection, first.Items, incoming, deleteRemoved: false);
        Assert.Empty(result.Deletes);
        Assert.Equal(["GET /health"], result.Kept);
        Assert.Equal(1, result.RemovableCount);
        Assert.Equal(["GET /healthz"], result.Added);
    }

    [Fact]
    public void Sync_follows_server_and_body_changes_but_keeps_edited_bodies()
    {
        var first = OpenApiImporter.Import(PetstoreV3, "u");
        var items = first.Items;
        var create = items.Single(i => i.Source?.Key == "POST /pets");
        create.Request!.Body.Raw = "{ \"name\": \"Mine\" }";
        first.Collection.Variables.Single(v => v.Key == "bearerToken").Value = "secret";

        var incoming = OpenApiImporter.Import(V3With("\"example\": \"Rex\"", "\"example\": \"Fido\"").Replace("{env}.example.com", "{env}.example.org"), "u");
        var result = CollectionSync.Merge(first.Collection, items, incoming, deleteRemoved: true);

        Assert.Equal("https://api.example.org/v1", result.Collection.Variables.Single(v => v.Key == "baseUrl").Value);
        Assert.Equal("secret", result.Collection.Variables.Single(v => v.Key == "bearerToken").Value);
        Assert.True(result.CollectionChanged);
        Assert.DoesNotContain(result.Upserts, i => i.Id == create.Id && i.Request!.Body.Raw.Contains("Fido"));
        Assert.Equal(1, result.Conflicts);
    }

    [Fact]
    public void Sync_moves_requests_when_their_tag_changes_and_cleans_empty_folders()
    {
        var first = OpenApiImporter.Import(PetstoreV3, "u");
        var incoming = OpenApiImporter.Import(PetstoreV3.Replace("\"tags\": [\"store\"]", "\"tags\": [\"files\"]"), "u");
        var result = CollectionSync.Merge(first.Collection, first.Items, incoming, deleteRemoved: true);

        var files = result.Upserts.Single(i => i.Kind == ItemKind.Folder && i.Name == "files");
        var upload = result.Upserts.Single(i => i.Source?.Key == "POST /store/upload");
        Assert.Equal(files.Id, upload.ParentId);
        Assert.Contains(first.Items.Single(i => i.Name == "store").Id, result.Deletes);
    }

    // ───────────── Storage ─────────────

    [Fact]
    public async Task Source_metadata_roundtrips_and_v1_workspaces_migrate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "postkid-tests", Guid.NewGuid().ToString("N"));
        var file = Path.Combine(dir, "ws.postkid");
        try
        {
            var ws = await Workspace.OpenAsync(file);
            var imported = OpenApiImporter.Import(PetstoreV3, "https://example.com/openapi.json");
            await ws.SaveCollectionTreeAsync(imported.Collection, imported.Items);

            var col = await ws.GetCollectionAsync(imported.Collection.Id);
            Assert.Equal("https://example.com/openapi.json", col!.Source!.Url);
            var items = await ws.GetItemsAsync(col.Id);
            Assert.Equal("{{baseUrl}}/pets?status=available", items.Single(i => i.Source?.Key == "GET /pets").Source!.Request!.Url);

            var again = OpenApiImporter.Import(PetstoreV3.Replace("\"/health\"", "\"/healthz\""), col.Source.Url);
            var result = CollectionSync.Merge(col, items, again, deleteRemoved: true);
            await ws.ApplyCollectionChangesAsync(result.Collection, result.Upserts, result.Deletes);
            var after = await ws.GetItemsAsync(col.Id);
            Assert.Contains(after, i => i.Source?.Key == "GET /healthz");
            Assert.DoesNotContain(after, i => i.Source?.Key == "GET /health");

            // Simulate a v1 file: drop the v2 columns and reset the version, then reopen.
            ws.Close();
            await using (var c = new SqliteConnection($"Data Source={file};Pooling=False"))
            {
                await c.OpenAsync();
                await using var cmd = c.CreateCommand();
                cmd.CommandText = "ALTER TABLE collections DROP COLUMN source; ALTER TABLE items DROP COLUMN source; UPDATE meta SET value = '1' WHERE key = 'schema_version';";
                await cmd.ExecuteNonQueryAsync();
            }
            var migrated = await Workspace.OpenAsync(file);
            var reloaded = await migrated.GetCollectionAsync(col.Id);
            Assert.NotNull(reloaded);
            Assert.Null(reloaded.Source);
            Assert.All(await migrated.GetItemsAsync(col.Id), i => Assert.Null(i.Source));
            migrated.Close();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
