using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using PostKid.Core.Http;
using PostKid.Core.Models;
using PostKid.Core.Text;

namespace PostKid.Cli;

/// <summary>JSON shapes returned by the MCP tools and printed by <c>--json</c> CLI commands.</summary>
internal static class Output
{
    public const int DefaultMaxBodyChars = 20_000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    public static string ToJson(object value) => JsonSerializer.Serialize(value, Json);

    // ───────────── Responses ─────────────

    public static object Response(ResponseResult r, int maxBodyChars = DefaultMaxBodyChars, bool includeRequest = true)
    {
        var (body, truncated, note) = BodyText(r, maxBodyChars);
        return new
        {
            ok = r.IsSuccess && r.StatusCode is >= 200 and < 400,
            status = r.StatusCode,
            reason = r.ReasonPhrase,
            error = r.Error,
            timeMs = Math.Round(r.Elapsed.TotalMilliseconds, 1),
            sizeBytes = r.SizeBytes,
            contentType = r.ContentType,
            headers = r.Headers.Select(h => new { name = h.Key, value = h.Value }),
            body,
            bodyTruncated = truncated ? true : (bool?)null,
            bodyNote = note,
            request = includeRequest
                ? new
                {
                    method = r.ResolvedMethod,
                    url = r.ResolvedUrl,
                    headers = r.RequestHeaders.Count == 0 ? null : r.RequestHeaders.Select(h => new { name = h.Key, value = h.Value }),
                }
                : null,
        };
    }

    /// <summary>The body as text (pretty-printed JSON/XML), cut at <paramref name="maxChars"/> (0 = no limit).</summary>
    public static (string? Body, bool Truncated, string? Note) BodyText(ResponseResult r, int maxChars)
    {
        if (r.Body.Length == 0)
            return (null, false, null);
        if (!r.LooksLikeText)
            return (null, false, $"Binary body ({BodyFormatter.FormatSize(r.SizeBytes)}, {r.ContentType ?? "unknown type"}) not shown.");

        var text = r.GetText();
        if (r.IsJson)
            text = BodyFormatter.TryFormatJson(text) ?? text;
        else if (r.IsXml)
            text = BodyFormatter.TryFormatXml(text) ?? text;

        if (maxChars > 0 && text.Length > maxChars)
            return (text[..maxChars], true, $"Body cut at {maxChars:N0} of {text.Length:N0} characters (raise maxBodyChars to see more).");
        return (text, false, r.Truncated ? "The stored history copy of this body was truncated." : null);
    }

    // ───────────── Collections and requests ─────────────

    public static object CollectionSummary(Collection c, int requestCount, int folderCount) => new
    {
        id = c.Id,
        name = c.Name,
        description = c.Description,
        requests = requestCount,
        folders = folderCount,
        openApiSource = c.Source?.Url,
        updatedAt = c.UpdatedAt,
    };

    public static object CollectionDetail(ItemPaths paths, bool includeTree = true)
    {
        var c = paths.Collection;
        return new
        {
            id = c.Id,
            name = c.Name,
            description = c.Description,
            variables = Variables(c.Variables),
            auth = Auth(c.Auth),
            source = c.Source is null ? null : new { kind = c.Source.Kind, url = c.Source.Url, specVersion = c.Source.SpecVersion, lastSyncedAt = c.Source.LastSyncedAt },
            items = includeTree ? Tree(paths, null) : null,
        };
    }

    private static List<object> Tree(ItemPaths paths, string? parentId) =>
        paths.ChildrenOf(parentId).Select(i => i.Kind == ItemKind.Folder
            ? (object)new { type = "folder", id = i.Id, name = i.Name, items = Tree(paths, i.Id) }
            : new { type = "request", id = i.Id, name = i.Name, method = i.Request?.Method, url = i.Request?.Url }).ToList();

    public static object RequestSummary(CollectionItem item, ItemPaths paths) => new
    {
        id = item.Id,
        path = paths.FullPath(item),
        collectionId = paths.Collection.Id,
        method = item.Request?.Method,
        url = item.Request?.Url,
    };

    public static object RequestDetail(CollectionItem item, ItemPaths paths)
    {
        var r = item.Request ?? new RequestDefinition();
        return new
        {
            id = item.Id,
            name = item.Name,
            path = paths.FullPath(item),
            collectionId = paths.Collection.Id,
            folderId = item.ParentId,
            method = r.Method,
            url = r.Url,
            queryParams = Variables(r.QueryParams),
            headers = Variables(r.Headers),
            body = Body(r.Body),
            auth = Auth(r.Auth),
            description = r.Description,
            generatedFrom = item.Source?.Key,
            updatedAt = item.UpdatedAt,
        };
    }

    private static object? Body(RequestBody b) => b.Mode switch
    {
        BodyMode.Raw => new { type = b.RawLanguage.ToString().ToLowerInvariant(), content = b.Raw },
        BodyMode.UrlEncoded => new { type = "urlencoded", fields = Variables(b.UrlEncoded) },
        BodyMode.FormData => new { type = "formdata", fields = b.FormData.Select(f => new { key = f.Key, value = f.Value, isFile = f.IsFile ? true : (bool?)null, enabled = f.Enabled ? (bool?)null : false }) },
        BodyMode.Binary => new { type = "binary", file = b.BinaryFilePath },
        _ => null,
    };

    public static object? Auth(AuthConfig a) => a.Type switch
    {
        AuthType.Inherit => new { type = "inherit" },
        AuthType.None => null,
        AuthType.Bearer => new { type = "bearer", token = a.BearerToken },
        AuthType.Basic => new { type = "basic", username = a.Username, password = a.Password },
        AuthType.ApiKey => (object)new { type = "apikey", name = a.ApiKeyName, value = a.ApiKeyValue, @in = a.ApiKeyLocation.ToString().ToLowerInvariant() },
        _ => null,
    };

    public static List<object>? Variables(IEnumerable<KeyValueEntry> entries)
    {
        var list = entries.Where(e => !e.IsEmpty)
            .Select(e => (object)new { key = e.Key, value = e.Value, enabled = e.Enabled ? (bool?)null : false, description = e.Description })
            .ToList();
        return list.Count == 0 ? null : list;
    }

    // ───────────── Environments and history ─────────────

    public static object Environment(EnvironmentModel e, string? activeId, bool includeValues) => new
    {
        id = e.Id,
        name = e.Name,
        isGlobals = e.IsGlobal ? true : (bool?)null,
        isActive = e.Id == activeId ? true : (bool?)null,
        variables = includeValues
            ? Variables(e.Variables)
            : e.Variables.Where(v => !v.IsEmpty).Select(v => (object)new { key = v.Key, enabled = v.Enabled ? (bool?)null : false }).ToList(),
    };

    public static object HistorySummary(HistoryEntry h) => new
    {
        id = h.Id,
        executedAt = h.ExecutedAt,
        method = h.Method,
        url = h.Url,
        status = h.StatusCode,
        error = h.Error,
        timeMs = Math.Round(h.DurationMs, 1),
        sizeBytes = h.SizeBytes,
        requestId = h.SourceItemId,
    };
}
