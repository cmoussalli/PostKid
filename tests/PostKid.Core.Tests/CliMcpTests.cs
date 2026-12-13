using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using PostKid.Cli;
using PostKid.Cli.Mcp;
using PostKid.Core.Models;

namespace PostKid.Core.Tests;

public sealed class CliMcpTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "postkid-cli-tests", Guid.NewGuid().ToString("N"));
    private string WorkspacePath => Path.Combine(_dir, "test.postkid");
    private WorkspaceHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _host = await WorkspaceHost.OpenAsync(WorkspacePath, new HostOptions());
    }

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task Save_request_creates_folders_and_is_found_by_path()
    {
        var ct = TestContext.Current.CancellationToken;
        await EditTools.CreateCollection(_host, "Petstore", variables: new() { ["baseUrl"] = "https://pets.example" }, ct: ct);

        var saved = Parse(await EditTools.SaveRequest(_host, collection: "petstore", name: "Get pet", folder: "Pets/Read",
            method: "get", url: "{{baseUrl}}/pets/1?verbose=true", headers: new() { ["Accept"] = "application/json" }, ct: ct));
        Assert.Equal("GET", saved.GetProperty("method").GetString());
        Assert.Equal("Petstore/Pets/Read/Get pet", saved.GetProperty("path").GetString());
        Assert.Equal("verbose", saved.GetProperty("queryParams")[0].GetProperty("key").GetString());

        var byPath = Parse(await ReadTools.GetRequest(_host, "Petstore/Pets/Read/Get pet", ct));
        Assert.Equal(saved.GetProperty("id").GetString(), byPath.GetProperty("id").GetString());

        var found = Parse(await ReadTools.FindRequests(_host, "pets get", ct: ct));
        Assert.Equal(1, found.GetProperty("total").GetInt32());

        var curl = await ReadTools.ExportCurl(_host, "Petstore/Pets/Read/Get pet", ct: ct);
        Assert.Contains("https://pets.example/pets/1?verbose=true", curl);
    }

    [Fact]
    public async Task Updating_a_request_only_changes_the_given_fields()
    {
        var ct = TestContext.Current.CancellationToken;
        await EditTools.CreateCollection(_host, "Api", ct: ct);
        var id = Parse(await EditTools.SaveRequest(_host, collection: "Api", name: "Create", method: "POST", url: "https://x.test/items",
            body: "{\"a\":1}", headers: new() { ["X-One"] = "1" }, ct: ct)).GetProperty("id").GetString()!;

        var updated = Parse(await EditTools.SaveRequest(_host, request: id, headers: new() { ["X-Two"] = "2" }, ct: ct));
        Assert.Equal("POST", updated.GetProperty("method").GetString());
        Assert.Equal(2, updated.GetProperty("headers").GetArrayLength());
        Assert.Equal("json", updated.GetProperty("body").GetProperty("type").GetString());
        Assert.Equal("{\"a\":1}", updated.GetProperty("body").GetProperty("content").GetString());
    }

    [Fact]
    public async Task Variables_environments_and_active_environment()
    {
        var ct = TestContext.Current.CancellationToken;
        await EditTools.CreateEnvironment(_host, "Staging", new() { ["token"] = "abc" }, activate: true, ct: ct);
        await EditTools.SetVariable(_host, "token", "xyz", environment: "staging", ct: ct);
        await EditTools.SetVariable(_host, "region", "eu", environment: "globals", ct: ct);

        var envs = Parse(await ReadTools.ListEnvironments(_host, ct: ct));
        var staging = envs.EnumerateArray().Single(e => e.GetProperty("name").GetString() == "Staging");
        Assert.True(staging.GetProperty("isActive").GetBoolean());
        Assert.Equal("xyz", staging.GetProperty("variables")[0].GetProperty("value").GetString());

        await EditTools.SetActiveEnvironment(_host, "none", ct);
        Assert.Null((await _host.GetSettingsAsync(ct)).ActiveEnvironmentId);

        // The desktop app polls this stamp to reload.
        Assert.NotNull(await _host.Workspace.GetExternalChangeAsync(ct));
    }

    [Fact]
    public async Task Delete_collection_requires_the_exact_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await EditTools.CreateCollection(_host, "Keep me", ct: ct);
        await Assert.ThrowsAsync<CliException>(() => EditTools.DeleteCollection(_host, "Keep me", "keep me", ct));
        await EditTools.DeleteCollection(_host, "Keep me", "Keep me", ct);
        Assert.Empty(await _host.Workspace.GetCollectionsAsync(ct));
    }

    [Fact]
    public async Task Read_only_host_refuses_changes()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ro = await WorkspaceHost.OpenAsync(WorkspacePath, new HostOptions { ReadOnly = true }, ct: ct);
        await Assert.ThrowsAsync<CliException>(() => EditTools.CreateCollection(ro, "Nope", ct: ct));
    }

    [Fact]
    public void Request_input_merges_query_and_guesses_body_type()
    {
        var def = new RequestInput
        {
            Url = "https://x.test/a?one=1",
            Query = new Dictionary<string, string> { ["two"] = "2" },
            Body = "<root/>",
            AuthToken = "t0k",
        }.ApplyTo();

        Assert.Equal("https://x.test/a?one=1&two=2", def.Url);
        Assert.Equal(2, def.QueryParams.Count);
        Assert.Equal(BodyMode.Raw, def.Body.Mode);
        Assert.Equal(RawLanguage.Xml, def.Body.RawLanguage);
        Assert.Equal(AuthType.Bearer, def.Auth.Type);
    }

    [Fact]
    public void Cli_args_parse_options_aliases_and_pairs()
    {
        var args = CliArgs.Parse(["send", "POST", "https://x.test", "-H", "A: 1", "--header=B: 2", "-i", "--var", "k=v"]);
        Assert.Equal(["send", "POST", "https://x.test"], args.Positionals);
        Assert.True(args.Has("--include"));
        Assert.Equal("2", args.GetPairs("--header", ':')!["B"]);
        Assert.Equal("v", args.GetPairs("--var", '=')!["k"]);
    }

    /// <summary>End to end: launches `postkid mcp` and talks to it with the official MCP client over stdio.</summary>
    [Fact]
    public async Task Mcp_server_over_stdio_lists_and_calls_tools()
    {
        var ct = TestContext.Current.CancellationToken;
        await EditTools.CreateCollection(_host, "E2E", ct: ct);

        var exe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "postkid.exe" : "postkid");
        Assert.True(File.Exists(exe), $"CLI not found next to the tests: {exe}");

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "postkid",
            Command = exe,
            Arguments = ["mcp", "--workspace", WorkspacePath, "--read-only"],
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);

        var tools = await client.ListToolsAsync(cancellationToken: ct);
        var names = tools.Select(t => t.Name).ToHashSet();
        Assert.Contains("run_request", names);
        Assert.Contains("send_request", names);
        Assert.DoesNotContain("save_request", names); // --read-only

        var info = await client.CallToolAsync("list_collections", new Dictionary<string, object?>(), cancellationToken: ct);
        Assert.NotEqual(true, info.IsError);
        var text = Assert.IsType<TextContentBlock>(info.Content[0]).Text;
        Assert.Equal("E2E", Parse(text)[0].GetProperty("name").GetString());

        var missing = await client.CallToolAsync("get_request", new Dictionary<string, object?> { ["request"] = "E2E/Nope" }, cancellationToken: ct);
        Assert.True(missing.IsError);
        Assert.Contains("No request at", Assert.IsType<TextContentBlock>(missing.Content[0]).Text);
    }
}
