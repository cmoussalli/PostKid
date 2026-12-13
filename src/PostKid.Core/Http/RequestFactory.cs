using System.Net.Http.Headers;
using System.Text;
using PostKid.Core.Models;

namespace PostKid.Core.Http;

public sealed class RequestBuildException(string message) : Exception(message);

/// <summary>Turns a <see cref="RequestDefinition"/> into a ready-to-send <see cref="HttpRequestMessage"/>.</summary>
public static class RequestFactory
{
    public const string DefaultUserAgent = "PostKid/1.0";

    public static HttpRequestMessage Build(
        RequestDefinition definition,
        VariableResolver variables,
        AuthConfig? inheritedAuth = null,
        bool addDefaultHeaders = true)
    {
        var method = variables.Resolve(definition.Method).Trim().ToUpperInvariant();
        if (method.Length == 0)
            method = "GET";

        var url = UrlHelper.EnsureScheme(variables.Resolve(definition.Url));
        if (url.Length == 0)
            throw new RequestBuildException("Enter a URL to send the request.");

        var auth = definition.Auth.Type == AuthType.Inherit ? inheritedAuth : definition.Auth;
        if (auth is { Type: AuthType.ApiKey, ApiKeyLocation: ApiKeyLocation.Query } && !string.IsNullOrWhiteSpace(auth.ApiKeyName))
        {
            var pair = Uri.EscapeDataString(variables.Resolve(auth.ApiKeyName)) + "=" + Uri.EscapeDataString(variables.Resolve(auth.ApiKeyValue));
            var (baseUrl, query, fragment) = UrlHelper.Split(url);
            url = baseUrl + "?" + (query.Length > 0 ? query + "&" : "") + pair + (fragment.Length > 0 ? "#" + fragment : "");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new RequestBuildException($"\"{url}\" is not a valid http(s) URL.");

        var message = new HttpRequestMessage(new HttpMethod(method), uri);

        // Collect headers first so the body can honour a user supplied Content-Type.
        var headers = definition.Headers
            .Where(h => h.Enabled && !string.IsNullOrWhiteSpace(h.Key))
            .Select(h => new KeyValueEntry(variables.Resolve(h.Key).Trim(), variables.Resolve(h.Value)))
            .ToList();

        string? userContentType = headers.LastOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;

        message.Content = BuildContent(definition.Body, variables, userContentType);

        foreach (var header in headers)
        {
            if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                // Multipart needs its generated boundary; anything else takes the user value verbatim.
                if (message.Content is not MultipartFormDataContent)
                {
                    message.Content ??= new ByteArrayContent([]);
                    message.Content.Headers.Remove("Content-Type");
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", header.Value);
                }
                continue;
            }

            if (!message.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                // Content-* headers can only live on the content object.
                message.Content ??= new ByteArrayContent([]);
                message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        ApplyAuth(message, auth, variables, headers);

        if (addDefaultHeaders)
        {
            if (!headers.Any(h => h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
                message.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
            if (!headers.Any(h => h.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase)))
                message.Headers.TryAddWithoutValidation("Accept", "*/*");
        }

        return message;
    }

    private static HttpContent? BuildContent(RequestBody body, VariableResolver variables, string? userContentType)
    {
        switch (body.Mode)
        {
            case BodyMode.Raw:
            {
                var bytes = Encoding.UTF8.GetBytes(variables.Resolve(body.Raw));
                var content = new ByteArrayContent(bytes);
                if (userContentType is null)
                    content.Headers.ContentType = new MediaTypeHeaderValue(RequestBody.ContentTypeFor(body.RawLanguage));
                return content;
            }
            case BodyMode.UrlEncoded:
                return new FormUrlEncodedContent(body.UrlEncoded
                    .Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key))
                    .Select(f => new KeyValuePair<string, string>(variables.Resolve(f.Key), variables.Resolve(f.Value))));
            case BodyMode.FormData:
            {
                var multipart = new MultipartFormDataContent();
                foreach (var field in body.FormData.Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key)))
                {
                    var name = variables.Resolve(field.Key);
                    if (field.IsFile)
                    {
                        var path = variables.Resolve(field.Value);
                        if (!File.Exists(path))
                            throw new RequestBuildException($"Form-data file not found: {path}");
                        var fileContent = new ByteArrayContent(File.ReadAllBytes(path));
                        fileContent.Headers.ContentType = new MediaTypeHeaderValue(MimeTypes.FromPath(path));
                        multipart.Add(fileContent, name, Path.GetFileName(path));
                    }
                    else
                    {
                        multipart.Add(new StringContent(variables.Resolve(field.Value), Encoding.UTF8), name);
                    }
                }
                return multipart;
            }
            case BodyMode.Binary:
            {
                if (string.IsNullOrWhiteSpace(body.BinaryFilePath))
                    return null;
                var path = variables.Resolve(body.BinaryFilePath);
                if (!File.Exists(path))
                    throw new RequestBuildException($"Body file not found: {path}");
                var content = new ByteArrayContent(File.ReadAllBytes(path));
                if (userContentType is null)
                    content.Headers.ContentType = new MediaTypeHeaderValue(MimeTypes.FromPath(path));
                return content;
            }
            default:
                return null;
        }
    }

    private static void ApplyAuth(HttpRequestMessage message, AuthConfig? auth, VariableResolver variables, List<KeyValueEntry> userHeaders)
    {
        if (auth is null)
            return;
        var hasAuthorization = userHeaders.Any(h => h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase));

        switch (auth.Type)
        {
            case AuthType.Bearer when !hasAuthorization:
                message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + variables.Resolve(auth.BearerToken).Trim());
                break;
            case AuthType.Basic when !hasAuthorization:
                var raw = variables.Resolve(auth.Username) + ":" + variables.Resolve(auth.Password);
                message.Headers.TryAddWithoutValidation("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)));
                break;
            case AuthType.ApiKey when auth.ApiKeyLocation == ApiKeyLocation.Header && !string.IsNullOrWhiteSpace(auth.ApiKeyName):
                var name = variables.Resolve(auth.ApiKeyName).Trim();
                if (!userHeaders.Any(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    message.Headers.TryAddWithoutValidation(name, variables.Resolve(auth.ApiKeyValue));
                break;
        }
    }

    /// <summary>Flattens request + content headers for display.</summary>
    public static List<KeyValueEntry> DescribeHeaders(HttpRequestMessage message)
    {
        var list = new List<KeyValueEntry>();
        foreach (var h in message.Headers)
            list.Add(new KeyValueEntry(h.Key, string.Join(", ", h.Value)));
        if (message.Content is not null)
        {
            foreach (var h in message.Content.Headers)
                list.Add(new KeyValueEntry(h.Key, string.Join(", ", h.Value)));
        }
        return list;
    }
}

internal static class MimeTypes
{
    public static string FromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".txt" or ".log" => "text/plain",
        ".csv" => "text/csv",
        ".html" or ".htm" => "text/html",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        _ => "application/octet-stream",
    };
}
