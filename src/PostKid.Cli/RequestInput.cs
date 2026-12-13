using PostKid.Core.Http;
using PostKid.Core.Models;

namespace PostKid.Cli;

/// <summary>Request fields as flat tool / command-line arguments. Null means "not given" (keep the base value).</summary>
internal sealed record RequestInput
{
    public string? Method { get; init; }
    public string? Url { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    public IReadOnlyDictionary<string, string>? Query { get; init; }
    public string? Body { get; init; }
    public string? BodyType { get; init; }
    public IReadOnlyDictionary<string, string>? FormFields { get; init; }
    public string? AuthType { get; init; }
    public string? AuthToken { get; init; }
    public string? AuthUsername { get; init; }
    public string? AuthPassword { get; init; }
    public string? ApiKeyName { get; init; }
    public string? ApiKeyValue { get; init; }
    public string? ApiKeyIn { get; init; }
    public string? Description { get; init; }

    public const string BodyTypes = "none, json, text, xml, html, javascript, urlencoded, formdata, binary";
    public const string AuthTypes = "inherit, none, bearer, basic, apikey";

    /// <summary>Applies the given fields on top of <paramref name="baseDefinition"/> (a copy is returned).</summary>
    public RequestDefinition ApplyTo(RequestDefinition? baseDefinition = null)
    {
        var def = baseDefinition?.Clone() ?? new RequestDefinition { Auth = new AuthConfig { Type = Core.Models.AuthType.Inherit } };

        if (!string.IsNullOrWhiteSpace(Method))
            def.Method = Method.Trim().ToUpperInvariant();

        if (Url is not null)
        {
            def.Url = Url.Trim();
            // Disabled params survive, enabled ones follow the new URL.
            def.QueryParams = UrlHelper.MergeFromUrl(def.Url, def.QueryParams);
        }

        if (Query is { Count: > 0 })
        {
            foreach (var (key, value) in Query)
            {
                def.QueryParams.RemoveAll(p => p.Key == key);
                def.QueryParams.Add(new KeyValueEntry(key, value));
            }
            def.Url = UrlHelper.WithQuery(def.Url, def.QueryParams);
        }

        if (Headers is not null)
        {
            foreach (var (key, value) in Headers)
            {
                def.Headers.RemoveAll(h => h.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                def.Headers.Add(new KeyValueEntry(key, value));
            }
        }

        ApplyBody(def);
        ApplyAuth(def);

        if (Description is not null)
            def.Description = Description.Length == 0 ? null : Description;

        return def;
    }

    private void ApplyBody(RequestDefinition def)
    {
        var type = BodyType?.Trim().ToLowerInvariant();
        if (type is null)
        {
            if (Body is not null)
                type = def.Body.Mode == BodyMode.Raw ? def.Body.RawLanguage.ToString().ToLowerInvariant() : GuessRawType(Body);
            else if (FormFields is not null)
                type = def.Body.Mode == BodyMode.UrlEncoded ? "urlencoded" : "formdata";
            else
                return;
        }

        var body = new RequestBody();
        switch (type)
        {
            case "none" or "":
                break;
            case "json" or "text" or "xml" or "html" or "javascript" or "js" or "raw":
                body.Mode = BodyMode.Raw;
                body.RawLanguage = type switch
                {
                    "json" => RawLanguage.Json,
                    "xml" => RawLanguage.Xml,
                    "html" => RawLanguage.Html,
                    "javascript" or "js" => RawLanguage.JavaScript,
                    "raw" => GuessRawType(Body ?? "") == "json" ? RawLanguage.Json : RawLanguage.Text,
                    _ => RawLanguage.Text,
                };
                body.Raw = Body ?? (def.Body.Mode == BodyMode.Raw ? def.Body.Raw : "");
                break;
            case "urlencoded" or "form-urlencoded" or "x-www-form-urlencoded" or "form":
                body.Mode = BodyMode.UrlEncoded;
                body.UrlEncoded = FormFields?.Select(kv => new KeyValueEntry(kv.Key, kv.Value)).ToList()
                                  ?? (def.Body.Mode == BodyMode.UrlEncoded ? def.Body.UrlEncoded : []);
                break;
            case "formdata" or "form-data" or "multipart":
                body.Mode = BodyMode.FormData;
                body.FormData = FormFields?.Select(kv => kv.Value.StartsWith('@')
                                        ? new KeyValueEntry(kv.Key, kv.Value[1..]) { IsFile = true }
                                        : new KeyValueEntry(kv.Key, kv.Value)).ToList()
                                ?? (def.Body.Mode == BodyMode.FormData ? def.Body.FormData : []);
                break;
            case "binary" or "file":
                body.Mode = BodyMode.Binary;
                body.BinaryFilePath = (Body ?? def.Body.BinaryFilePath)?.TrimStart('@');
                break;
            default:
                throw new CliException($"Unknown body type \"{BodyType}\". Use one of: {BodyTypes}.");
        }
        def.Body = body;
    }

    private static string GuessRawType(string body)
    {
        var t = body.TrimStart();
        return t.StartsWith('{') || t.StartsWith('[') ? "json" : t.StartsWith('<') ? "xml" : "text";
    }

    private void ApplyAuth(RequestDefinition def)
    {
        if (AuthType is null)
        {
            // Allow "just give me a token" without spelling out the type.
            if (AuthToken is not null)
                def.Auth = new AuthConfig { Type = Core.Models.AuthType.Bearer, BearerToken = AuthToken };
            return;
        }

        def.Auth = AuthType.Trim().ToLowerInvariant() switch
        {
            "inherit" or "" => new AuthConfig { Type = Core.Models.AuthType.Inherit },
            "none" => new AuthConfig { Type = Core.Models.AuthType.None },
            "bearer" => new AuthConfig { Type = Core.Models.AuthType.Bearer, BearerToken = AuthToken ?? "" },
            "basic" => new AuthConfig { Type = Core.Models.AuthType.Basic, Username = AuthUsername ?? "", Password = AuthPassword ?? "" },
            "apikey" or "api-key" or "api_key" => new AuthConfig
            {
                Type = Core.Models.AuthType.ApiKey,
                ApiKeyName = string.IsNullOrWhiteSpace(ApiKeyName) ? "X-API-Key" : ApiKeyName,
                ApiKeyValue = ApiKeyValue ?? AuthToken ?? "",
                ApiKeyLocation = string.Equals(ApiKeyIn?.Trim(), "query", StringComparison.OrdinalIgnoreCase) ? ApiKeyLocation.Query : ApiKeyLocation.Header,
            },
            _ => throw new CliException($"Unknown auth type \"{AuthType}\". Use one of: {AuthTypes}."),
        };
    }
}
