using System.Text.Json;
using System.Text.Json.Serialization;

namespace PostKid.Core.Models;

/// <summary>A key/value row (query param, header, url-encoded field, variable...).</summary>
public sealed class KeyValueEntry
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string? Description { get; set; }

    /// <summary>Only used by multipart form-data fields.</summary>
    public bool IsFile { get; set; }

    public KeyValueEntry() { }

    public KeyValueEntry(string key, string value, bool enabled = true)
    {
        Key = key;
        Value = value;
        Enabled = enabled;
    }

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(Key) && string.IsNullOrEmpty(Value);
}

public enum BodyMode { None, Raw, UrlEncoded, FormData, Binary }

public enum RawLanguage { Json, Text, Xml, Html, JavaScript }

public sealed class RequestBody
{
    public BodyMode Mode { get; set; } = BodyMode.None;
    public RawLanguage RawLanguage { get; set; } = RawLanguage.Json;
    public string Raw { get; set; } = "";
    public List<KeyValueEntry> UrlEncoded { get; set; } = [];
    /// <summary>Multipart fields. When <see cref="KeyValueEntry.IsFile"/> is set, Value holds a file path.</summary>
    public List<KeyValueEntry> FormData { get; set; } = [];
    public string? BinaryFilePath { get; set; }

    public static string ContentTypeFor(RawLanguage language) => language switch
    {
        RawLanguage.Json => "application/json",
        RawLanguage.Xml => "application/xml",
        RawLanguage.Html => "text/html",
        RawLanguage.JavaScript => "application/javascript",
        _ => "text/plain",
    };
}

public enum AuthType { Inherit, None, Bearer, Basic, ApiKey }

public enum ApiKeyLocation { Header, Query }

public sealed class AuthConfig
{
    public AuthType Type { get; set; } = AuthType.Inherit;
    public string BearerToken { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string ApiKeyName { get; set; } = "X-API-Key";
    public string ApiKeyValue { get; set; } = "";
    public ApiKeyLocation ApiKeyLocation { get; set; } = ApiKeyLocation.Header;
}

/// <summary>Everything needed to describe (and later replay) an HTTP request.</summary>
public sealed class RequestDefinition
{
    public string Method { get; set; } = "GET";

    /// <summary>The URL as typed, including the query string of enabled params. May contain {{variables}}.</summary>
    public string Url { get; set; } = "";

    /// <summary>All query params, including disabled ones (which are not part of <see cref="Url"/>).</summary>
    public List<KeyValueEntry> QueryParams { get; set; } = [];
    public List<KeyValueEntry> Headers { get; set; } = [];
    public RequestBody Body { get; set; } = new();
    public AuthConfig Auth { get; set; } = new();
    public string? Description { get; set; }

    public RequestDefinition Clone() =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(this, CoreJson.Default.RequestDefinition), CoreJson.Default.RequestDefinition)!;

    public static readonly string[] StandardMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
}
