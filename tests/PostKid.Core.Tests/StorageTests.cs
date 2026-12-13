using PostKid.Core.Interop;
using PostKid.Core.Models;
using PostKid.Core.Storage;

namespace PostKid.Core.Tests;

public sealed class StorageTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "postkid-tests", Guid.NewGuid().ToString("N"));
    private Workspace _ws = null!;

    public async ValueTask InitializeAsync() => _ws = await Workspace.OpenAsync(Path.Combine(_dir, "sub", "test.postkid"));

    public ValueTask DisposeAsync()
    {
        _ws.Close();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Creates_file_with_globals_and_reopens()
    {
        Assert.True(File.Exists(_ws.FilePath));
        var globals = await _ws.GetGlobalsAsync();
        Assert.True(globals.IsGlobal);

        _ws.Close();
        var again = await Workspace.OpenAsync(_ws.FilePath);
        Assert.Single(await again.GetEnvironmentsAsync(), e => e.IsGlobal);
        again.Close();
    }

    [Fact]
    public async Task Collections_and_items_roundtrip_and_cascade()
    {
        var col = new Collection { Name = "API", Variables = [new("base", "http://x")], Auth = new AuthConfig { Type = AuthType.Bearer, BearerToken = "t" } };
        await _ws.SaveCollectionAsync(col);
        var folder = new CollectionItem { CollectionId = col.Id, Kind = ItemKind.Folder, Name = "Users" };
        await _ws.SaveItemAsync(folder);
        var req = new CollectionItem
        {
            CollectionId = col.Id, ParentId = folder.Id, Kind = ItemKind.Request, Name = "List",
            Request = new RequestDefinition { Method = "GET", Url = "{{base}}/users", Headers = [new("A", "1")] },
        };
        await _ws.SaveItemAsync(req);

        var loaded = (await _ws.GetCollectionsAsync()).Single();
        Assert.Equal("API", loaded.Name);
        Assert.Equal(AuthType.Bearer, loaded.Auth.Type);
        Assert.Equal("http://x", loaded.Variables.Single().Value);

        var item = await _ws.GetItemAsync(req.Id);
        Assert.Equal("{{base}}/users", item!.Request!.Url);
        Assert.Equal(folder.Id, item.ParentId);
        Assert.Equal(1, await _ws.NextSortOrderAsync(col.Id, null));

        await _ws.DeleteItemAsync(folder.Id);
        Assert.Null(await _ws.GetItemAsync(req.Id));

        await _ws.SaveItemAsync(new CollectionItem { CollectionId = col.Id, Kind = ItemKind.Request, Name = "x", Request = new() });
        await _ws.DeleteCollectionAsync(col.Id);
        Assert.Empty(await _ws.GetItemsAsync());
    }

    [Fact]
    public async Task Settings_roundtrip()
    {
        var s = await _ws.GetSettingsAsync();
        Assert.Equal(30, s.RequestTimeoutSeconds);
        s.Theme = ThemePreference.Dark;
        s.VerifySsl = false;
        await _ws.SaveSettingsAsync(s);
        var again = await _ws.GetSettingsAsync();
        Assert.Equal(ThemePreference.Dark, again.Theme);
        Assert.False(again.VerifySsl);
    }

    [Fact]
    public async Task History_is_pruned_and_searchable()
    {
        for (var i = 0; i < 5; i++)
        {
            await _ws.AddHistoryAsync(new HistoryEntry
            {
                ExecutedAt = DateTimeOffset.UtcNow.AddSeconds(i),
                Method = "GET",
                Url = $"http://h/{i}",
                StatusCode = 200,
                ResponseBody = [1, 2, 3],
                ResponseHeaders = [new("Content-Type", "application/json")],
            }, keepLatest: 3);
        }
        var list = await _ws.GetHistoryAsync();
        Assert.Equal(["http://h/4", "http://h/3", "http://h/2"], list.Select(h => h.Url));
        Assert.Null(list[0].ResponseBody);

        var full = await _ws.GetHistoryEntryAsync(list[0].Id);
        Assert.Equal([1, 2, 3], full!.ResponseBody);
        Assert.Single(await _ws.GetHistoryAsync(search: "h/3"));
        Assert.Empty(await _ws.GetHistoryAsync(search: "100%"));

        await _ws.ClearHistoryAsync();
        Assert.Empty(await _ws.GetHistoryAsync());
    }

    [Fact]
    public async Task Backup_creates_openable_copy()
    {
        await _ws.SaveCollectionAsync(new Collection { Name = "Copied" });
        var dest = Path.Combine(_dir, "copy", "moved.postkid");
        await _ws.BackupToAsync(dest);
        var copy = await Workspace.OpenAsync(dest);
        Assert.Equal("Copied", (await copy.GetCollectionsAsync()).Single().Name);
        copy.Close();
    }

    [Fact]
    public async Task Postman_import_export_roundtrip()
    {
        const string json = """
        {
          "info": { "name": "Demo", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
          "auth": { "type": "bearer", "bearer": [ { "key": "token", "value": "{{token}}", "type": "string" } ] },
          "variable": [ { "key": "base", "value": "https://api.demo" } ],
          "item": [
            { "name": "Users", "item": [
              { "name": "Create", "request": {
                  "method": "POST",
                  "header": [ { "key": "X-A", "value": "1" }, { "key": "X-B", "value": "2", "disabled": true } ],
                  "url": { "raw": "{{base}}/users?x=1&y=2", "query": [ { "key": "x", "value": "1" }, { "key": "y", "value": "2", "disabled": true } ] },
                  "body": { "mode": "raw", "raw": "{\"a\":1}", "options": { "raw": { "language": "json" } } }
              } }
            ] },
            { "name": "Ping", "request": { "method": "GET", "url": "{{base}}/ping", "auth": { "type": "noauth" } } }
          ]
        }
        """;
        var imported = PostmanImporter.ImportCollection(json);
        Assert.Equal("Demo", imported.Collection.Name);
        Assert.Equal(AuthType.Bearer, imported.Collection.Auth.Type);
        Assert.Equal(3, imported.Items.Count);

        var create = imported.Items.Single(i => i.Name == "Create");
        Assert.Equal("{{base}}/users?x=1", create.Request!.Url);
        Assert.False(create.Request.QueryParams[1].Enabled);
        Assert.False(create.Request.Headers[1].Enabled);
        Assert.Equal(BodyMode.Raw, create.Request.Body.Mode);
        Assert.Equal(AuthType.Inherit, create.Request.Auth.Type);
        Assert.Equal(AuthType.None, imported.Items.Single(i => i.Name == "Ping").Request!.Auth.Type);

        await _ws.SaveCollectionTreeAsync(imported.Collection, imported.Items);
        var items = await _ws.GetItemsAsync(imported.Collection.Id);
        var exported = PostmanExporter.ExportCollection(imported.Collection, items);
        var again = PostmanImporter.ImportCollection(exported);
        Assert.Equal(3, again.Items.Count);
        Assert.Equal("{{base}}/users?x=1", again.Items.Single(i => i.Name == "Create").Request!.Url);
    }

    [Fact]
    public void Postman_environment_import()
    {
        const string json = """{ "name": "Prod", "values": [ { "key": "base", "value": "https://p", "enabled": true }, { "key": "off", "value": "x", "enabled": false } ] }""";
        Assert.True(PostmanImporter.LooksLikeEnvironment(json));
        var env = PostmanImporter.ImportEnvironment(json);
        Assert.Equal("Prod", env.Name);
        Assert.False(env.Variables[1].Enabled);
    }
}
