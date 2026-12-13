using System.Net;
using System.Text;
using PostKid.Core.Http;
using PostKid.Core.Interop;
using PostKid.Core.Models;

namespace PostKid.Core.Tests;

public class VariableResolverTests
{
    [Fact]
    public void Resolves_by_scope_priority_and_leaves_unknowns()
    {
        var env = new[] { new KeyValueEntry("host", "env.example.com") };
        var collection = new[] { new KeyValueEntry("host", "col.example.com"), new KeyValueEntry("version", "v2") };
        var globals = new[] { new KeyValueEntry("token", "g-token") };
        var r = new VariableResolver(env, collection, globals);

        Assert.Equal("https://env.example.com/v2/{{missing}}?t=g-token", r.Resolve("https://{{host}}/{{ version }}/{{missing}}?t={{token}}"));
        Assert.Equal(["missing"], r.FindUnresolved("{{host}}/{{missing}}"));
    }

    [Fact]
    public void Disabled_variables_are_ignored_and_nested_references_resolve()
    {
        var r = new VariableResolver(
            [new KeyValueEntry("a", "x", enabled: false), new KeyValueEntry("base", "{{scheme}}://api")],
            [new KeyValueEntry("a", "fallback"), new KeyValueEntry("scheme", "https")]);
        Assert.Equal("fallback", r.Resolve("{{a}}"));
        Assert.Equal("https://api", r.Resolve("{{base}}"));
    }

    [Fact]
    public void Self_reference_does_not_loop_forever()
    {
        var r = new VariableResolver([new KeyValueEntry("x", "{{x}}")]);
        Assert.Equal("{{x}}", r.Resolve("{{x}}"));
    }

    [Fact]
    public void Dynamic_variables()
    {
        Assert.True(Guid.TryParse(VariableResolver.Empty.Resolve("{{$guid}}"), out _));
        Assert.True(long.TryParse(VariableResolver.Empty.Resolve("{{$timestamp}}"), out _));
    }
}

public class UrlHelperTests
{
    [Fact]
    public void Parses_and_rebuilds_query()
    {
        var parsed = UrlHelper.ParseQuery(UrlHelper.Split("https://x.io/a?b=1&c&d={{v}}#frag").Query);
        Assert.Equal(3, parsed.Count);
        Assert.Equal(("c", ""), (parsed[1].Key, parsed[1].Value));
        Assert.Equal("{{v}}", parsed[2].Value);

        parsed[0].Enabled = false;
        Assert.Equal("https://x.io/a?c&d={{v}}#frag", UrlHelper.WithQuery("https://x.io/a?b=1&c&d={{v}}#frag", parsed));
    }

    [Fact]
    public void Merge_keeps_disabled_rows()
    {
        var existing = new List<KeyValueEntry>
        {
            new("a", "1"),
            new("off", "x", enabled: false),
            new("b", "2"),
        };
        var merged = UrlHelper.MergeFromUrl("http://h/?a=10&b=20&c=30", existing);
        Assert.Equal(["a", "off", "b", "c"], merged.Select(m => m.Key));
        Assert.Equal(["10", "x", "20", "30"], merged.Select(m => m.Value));
        Assert.False(merged[1].Enabled);
    }

    [Fact]
    public void Adds_scheme_when_missing() => Assert.Equal("http://localhost:5000", UrlHelper.EnsureScheme("localhost:5000"));
}

public class RequestFactoryTests
{
    [Fact]
    public async Task Builds_json_request_with_bearer_and_variables()
    {
        var def = new RequestDefinition
        {
            Method = "post",
            Url = "{{base}}/users?expand=1",
            Headers = [new("X-Trace", "{{trace}}"), new("X-Off", "1", enabled: false)],
            Body = new RequestBody { Mode = BodyMode.Raw, RawLanguage = RawLanguage.Json, Raw = """{"name":"{{name}}"}""" },
            Auth = new AuthConfig { Type = AuthType.Bearer, BearerToken = "{{token}}" },
        };
        var vars = new VariableResolver([new KeyValueEntry("base", "https://api.test"), new KeyValueEntry("trace", "t1"), new KeyValueEntry("name", "Ada"), new KeyValueEntry("token", "abc")]);

        using var msg = RequestFactory.Build(def, vars);

        Assert.Equal(HttpMethod.Post, msg.Method);
        Assert.Equal("https://api.test/users?expand=1", msg.RequestUri!.ToString());
        Assert.Equal("Bearer abc", msg.Headers.Authorization!.ToString());
        Assert.Equal("t1", msg.Headers.GetValues("X-Trace").Single());
        Assert.False(msg.Headers.Contains("X-Off"));
        Assert.Equal("application/json", msg.Content!.Headers.ContentType!.ToString());
        Assert.Equal("""{"name":"Ada"}""", await msg.Content.ReadAsStringAsync());
    }

    [Fact]
    public void User_content_type_wins_and_inherited_auth_applies()
    {
        var def = new RequestDefinition
        {
            Method = "PUT",
            Url = "http://h/x",
            Headers = [new("Content-Type", "application/vnd.custom+json")],
            Body = new RequestBody { Mode = BodyMode.Raw, Raw = "{}" },
            Auth = new AuthConfig { Type = AuthType.Inherit },
        };
        var inherited = new AuthConfig { Type = AuthType.Basic, Username = "u", Password = "p" };

        using var msg = RequestFactory.Build(def, VariableResolver.Empty, inherited);

        Assert.Equal("application/vnd.custom+json", msg.Content!.Headers.ContentType!.ToString());
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p")), msg.Headers.Authorization!.ToString());
    }

    [Fact]
    public void Api_key_in_query_is_appended()
    {
        var def = new RequestDefinition
        {
            Url = "https://h/x?a=1",
            Auth = new AuthConfig { Type = AuthType.ApiKey, ApiKeyName = "key", ApiKeyValue = "s e", ApiKeyLocation = ApiKeyLocation.Query },
        };
        using var msg = RequestFactory.Build(def, VariableResolver.Empty);
        Assert.Equal("https://h/x?a=1&key=s%20e", msg.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Invalid_url_throws_friendly_error() =>
        Assert.Throws<RequestBuildException>(() => RequestFactory.Build(new RequestDefinition { Url = "ftp://nope" }, VariableResolver.Empty));

    [Fact]
    public async Task Url_encoded_body()
    {
        var def = new RequestDefinition
        {
            Method = "POST",
            Url = "http://h",
            Body = new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = [new("a", "1 2"), new("b", "x", enabled: false)] },
        };
        using var msg = RequestFactory.Build(def, VariableResolver.Empty);
        Assert.Equal("a=1+2", await msg.Content!.ReadAsStringAsync());
        Assert.Equal("application/x-www-form-urlencoded", msg.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public void Curl_export()
    {
        var def = new RequestDefinition
        {
            Method = "POST",
            Url = "https://h/x",
            Headers = [new("X-A", "it's")],
            Body = new RequestBody { Mode = BodyMode.Raw, Raw = "{\"a\":1}" },
        };
        var curl = CurlExporter.ToCurl(def, VariableResolver.Empty);
        Assert.Contains("curl -X POST 'https://h/x'", curl);
        Assert.Contains("-H 'X-A: it'\\''s'", curl);
        Assert.Contains("--data-raw '{\"a\":1}'", curl);
        Assert.Contains("Content-Type: application/json", curl);
    }
}

public class RequestExecutorTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    [Fact]
    public async Task Captures_status_headers_and_body()
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json"),
            Headers = { { "X-Req", "42" } },
        }));
        using var exec = new RequestExecutor(new ExecutorOptions(), handler);
        using var req = new HttpRequestMessage(HttpMethod.Get, "http://h/");

        var result = await exec.SendAsync(req);

        Assert.Equal(201, result.StatusCode);
        Assert.True(result.IsJson);
        Assert.Equal("{\"ok\":true}", result.GetText());
        Assert.Contains(result.Headers, h => h.Key == "X-Req" && h.Value == "42");
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Timeout_and_cancel_are_reported()
    {
        using var exec = new RequestExecutor(new ExecutorOptions(TimeoutSeconds: 1), new StubHandlerWithToken());
        var timeout = await exec.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://h/"));
        Assert.Contains("timed out", timeout.Error);

        using var cts = new CancellationTokenSource(50);
        using var exec2 = new RequestExecutor(new ExecutorOptions(TimeoutSeconds: 0), new StubHandlerWithToken());
        var cancelled = await exec2.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://h/"), cts.Token);
        Assert.True(cancelled.Cancelled);
    }

    private sealed class StubHandlerWithToken : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(10_000, cancellationToken);
            return new HttpResponseMessage();
        }
    }
}
