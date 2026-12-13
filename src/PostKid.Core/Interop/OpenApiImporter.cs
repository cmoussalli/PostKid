using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PostKid.Core.Models;

namespace PostKid.Core.Interop;

/// <summary>
/// Turns an OpenAPI 3.x / Swagger 2.0 document (JSON) into a collection: one folder per tag,
/// one request per operation. Every generated item carries an <see cref="ItemSource"/> so the
/// collection can later be re-synced with <see cref="CollectionSync"/>.
/// </summary>
public static partial class OpenApiImporter
{
    public const string BaseUrlVariable = "baseUrl";

    private static readonly string[] HttpMethods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>True when the text is a JSON object with an "openapi" or "swagger" version field.</summary>
    public static bool LooksLikeOpenApi(string text)
    {
        try
        {
            return Parse(text) is { } root && (root["openapi"] is JsonValue || root["swagger"] is JsonValue);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string OperationKey(string method, string path) => $"{method.ToUpperInvariant()} {path}";
    public static string TagKey(string tag) => "tag:" + tag;

    /// <param name="text">The OpenAPI document (JSON).</param>
    /// <param name="sourceUrl">Where it was loaded from; used to resolve relative server URLs and stored for re-sync.</param>
    public static ImportedCollection Import(string text, string? sourceUrl)
    {
        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (!trimmed.StartsWith('{'))
        {
            if (YamlHint().IsMatch(trimmed))
                throw new FormatException("This looks like a YAML OpenAPI document. Only JSON is supported – most APIs also publish an openapi.json / swagger.json.");
            throw new FormatException("The document is not JSON. Expected an OpenAPI 3.x or Swagger 2.0 JSON document.");
        }

        var root = Parse(trimmed) ?? throw new FormatException("Not a JSON object.");
        bool isV2;
        if (Str(root["openapi"]) is { } v3)
        {
            if (!v3.StartsWith('3'))
                throw new FormatException($"Unsupported OpenAPI version {v3}.");
            isV2 = false;
        }
        else if (Str(root["swagger"]) is { } v2)
        {
            if (!v2.StartsWith('2'))
                throw new FormatException($"Unsupported Swagger version {v2}.");
            isV2 = true;
        }
        else
        {
            throw new FormatException("Missing \"openapi\" / \"swagger\" field – is this an OpenAPI document?");
        }

        return new Builder(root, isV2, sourceUrl).Build();
    }

    private static JsonObject? Parse(string text) =>
        JsonNode.Parse(text.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;

    [GeneratedRegex(@"^(---\s*)?(openapi|swagger)\s*:", RegexOptions.Multiline)]
    private static partial Regex YamlHint();

    [GeneratedRegex(@"\{([^{}/]+)\}")]
    private static partial Regex PathParam();

    private sealed class Builder(JsonObject root, bool isV2, string? sourceUrl)
    {
        private readonly List<KeyValueEntry> _variables = [];
        private readonly Dictionary<string, AuthConfig?> _schemeCache = new(StringComparer.Ordinal);
        private AuthConfig _collectionAuth = new() { Type = AuthType.None };

        public ImportedCollection Build()
        {
            var info = root["info"] as JsonObject;
            _variables.Add(new KeyValueEntry(BaseUrlVariable, BaseUrl()) { Description = "Server URL from the OpenAPI document" });
            _collectionAuth = AuthFor(root["security"]) ?? new AuthConfig { Type = AuthType.None };

            var collection = new Collection
            {
                Name = OneLine(Str(info?["title"])) ?? "OpenAPI import",
                Description = Str(info?["description"]),
                Auth = _collectionAuth,
            };

            // Group operations by their first tag, in the order the document declares its tags.
            var groups = new List<(string? Tag, List<CollectionItem> Requests)>();
            var byTag = new Dictionary<string, List<CollectionItem>>(StringComparer.Ordinal);
            foreach (var tag in (root["tags"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Str(tag["name"]) is { } name && !byTag.ContainsKey(name))
                {
                    byTag[name] = [];
                    groups.Add((name, byTag[name]));
                }
            }
            var untagged = new List<CollectionItem>();

            foreach (var (path, pathNode) in root["paths"] as JsonObject ?? [])
            {
                if (Resolve(pathNode) is not JsonObject pathItem)
                    continue;
                foreach (var (methodName, opNode) in pathItem)
                {
                    var method = methodName.ToLowerInvariant();
                    if (!HttpMethods.Contains(method) || opNode is not JsonObject op)
                        continue;

                    var tag = (op["tags"] as JsonArray)?.Select(Str).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                    var item = BuildRequest(collection.Id, path, method, pathItem, op, tag);
                    if (tag is null)
                    {
                        untagged.Add(item);
                        continue;
                    }
                    if (!byTag.TryGetValue(tag, out var list))
                    {
                        byTag[tag] = list = [];
                        groups.Add((tag, list));
                    }
                    list.Add(item);
                }
            }

            var items = new List<CollectionItem>();
            var order = 0;
            foreach (var (tag, requests) in groups)
            {
                if (requests.Count == 0)
                    continue;
                var folder = new CollectionItem
                {
                    CollectionId = collection.Id,
                    Kind = ItemKind.Folder,
                    Name = tag!,
                    SortOrder = order++,
                    Source = new ItemSource { Key = TagKey(tag!), Name = tag! },
                };
                items.Add(folder);
                for (var i = 0; i < requests.Count; i++)
                {
                    requests[i].ParentId = folder.Id;
                    requests[i].SortOrder = i;
                }
                items.AddRange(requests);
            }
            foreach (var request in untagged)
            {
                request.SortOrder = order++;
                items.Add(request);
            }

            collection.Variables = _variables;
            collection.Source = new CollectionSource
            {
                Kind = CollectionSource.OpenApiKind,
                Url = sourceUrl ?? "",
                SpecVersion = Str(info?["version"]),
                LastSyncedAt = DateTimeOffset.UtcNow,
                Variables = _variables.Select(CloneEntry).ToList(),
                Auth = CloneAuth(_collectionAuth),
                Description = collection.Description,
            };
            return new ImportedCollection(collection, items);
        }

        // ───────────── Servers ─────────────

        private Uri? SourceUri => Uri.TryCreate(sourceUrl, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? u : null;

        private string BaseUrl()
        {
            if (isV2)
            {
                var src = SourceUri;
                var scheme = (root["schemes"] as JsonArray)?.Select(Str).FirstOrDefault(s => s is "https" or "http")
                             ?? src?.Scheme ?? "https";
                var host = Str(root["host"]) ?? src?.Authority ?? "localhost";
                var basePath = Str(root["basePath"]) ?? "";
                return $"{scheme}://{host}{basePath}".TrimEnd('/');
            }
            return ServerUrl(root["servers"]) ?? (SourceUri is { } s ? $"{s.Scheme}://{s.Authority}" : "http://localhost");
        }

        /// <summary>Resolves servers[0] (variables substituted, relative URLs made absolute against the document URL).</summary>
        private string? ServerUrl(JsonNode? servers)
        {
            if ((servers as JsonArray)?.FirstOrDefault() is not JsonObject server || Str(server["url"]) is not { } url)
                return null;
            if (server["variables"] is JsonObject vars)
            {
                foreach (var (name, v) in vars)
                    url = url.Replace("{" + name + "}", Str(v?["default"]) ?? "", StringComparison.Ordinal);
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var abs) || abs.Scheme is not ("http" or "https"))
            {
                if (SourceUri is { } src && Uri.TryCreate(src, url, out var resolved))
                    url = resolved.ToString();
            }
            return url.TrimEnd('/');
        }

        // ───────────── Operations ─────────────

        private CollectionItem BuildRequest(string collectionId, string path, string method, JsonObject pathItem, JsonObject op, string? tag)
        {
            var upper = method.ToUpperInvariant();
            var key = OperationKey(upper, path);
            var name = OneLine(Str(op["summary"])) ?? OneLine(Str(op["operationId"])) ?? key;

            var opServer = ServerUrl(op["servers"]) ?? ServerUrl(pathItem["servers"]);
            var urlPath = PathParam().Replace(path, "{{$1}}");
            var def = new RequestDefinition
            {
                Method = upper,
                Auth = OperationAuth(op),
            };

            var parameters = MergedParameters(pathItem, op);
            var pathParams = new List<string>();
            foreach (var p in parameters)
            {
                var pName = Str(p["name"]);
                if (string.IsNullOrEmpty(pName))
                    continue;
                var required = p["required"]?.GetValueKind() == JsonValueKind.True;
                switch (Str(p["in"]))
                {
                    case "query":
                        def.QueryParams.Add(new KeyValueEntry(pName, ParameterValue(p), required) { Description = OneLine(Str(p["description"])) });
                        break;
                    case "header":
                        if (pName.Equals("Accept", StringComparison.OrdinalIgnoreCase) || pName.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                            || pName.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                            break;
                        def.Headers.Add(new KeyValueEntry(pName, ParameterValue(p), required) { Description = OneLine(Str(p["description"])) });
                        break;
                    case "path":
                        var desc = OneLine(Str(p["description"]));
                        pathParams.Add(desc is null ? $"- {pName}" : $"- {pName}: {desc}");
                        break;
                }
            }

            def.Url = Http.UrlHelper.WithQuery((opServer ?? "{{" + BaseUrlVariable + "}}") + urlPath, def.QueryParams);
            def.Body = isV2 ? BodyV2(op, parameters, def.Headers) : BodyV3(op, def.Headers);
            if (AcceptType(op) is { } accept)
                def.Headers.Insert(0, new KeyValueEntry("Accept", accept));

            var description = Str(op["description"]) ?? (name == Str(op["summary"]) ? null : Str(op["summary"]));
            if (op["deprecated"]?.GetValueKind() == JsonValueKind.True)
                description = "**Deprecated.**" + (description is null ? "" : "\n\n" + description);
            if (pathParams.Count > 0)
                description = (description is null ? "" : description + "\n\n") + "Path parameters:\n" + string.Join('\n', pathParams);
            def.Description = description;

            return new CollectionItem
            {
                CollectionId = collectionId,
                Kind = ItemKind.Request,
                Name = name,
                Request = def,
                Source = new ItemSource
                {
                    Key = key,
                    Name = name,
                    FolderKey = tag is null ? null : TagKey(tag),
                    Request = def.Clone(),
                },
            };
        }

        /// <summary>Path-level parameters overridden by operation-level ones (same name + location).</summary>
        private List<JsonObject> MergedParameters(JsonObject pathItem, JsonObject op)
        {
            var result = new List<JsonObject>();
            foreach (var source in new[] { pathItem["parameters"], op["parameters"] })
            {
                foreach (var node in source as JsonArray ?? [])
                {
                    if (Resolve(node) is not JsonObject p)
                        continue;
                    result.RemoveAll(x => Str(x["name"]) == Str(p["name"]) && Str(x["in"]) == Str(p["in"]));
                    result.Add(p);
                }
            }
            return result;
        }

        private string ParameterValue(JsonObject p)
        {
            var schema = Resolve(p["schema"]) as JsonObject;
            var value = p["example"]
                ?? FirstExample(p["examples"])
                ?? p["x-example"]
                ?? p["default"]
                ?? (p["enum"] as JsonArray)?.FirstOrDefault()
                ?? schema?["example"]
                ?? schema?["default"]
                ?? (schema?["enum"] as JsonArray)?.FirstOrDefault()
                ?? ItemValue(p["items"])           // Swagger 2 array parameter
                ?? ItemValue(schema?["items"]);    // OpenAPI 3 array parameter
            return value switch
            {
                null => "",
                JsonArray a => string.Join(',', a.Select(x => Str(x) ?? "")),
                JsonObject o => o.ToJsonString(),
                _ => Str(value) ?? "",
            };
        }

        private JsonNode? ItemValue(JsonNode? items) =>
            Resolve(items) is JsonObject i ? i["example"] ?? i["default"] ?? (i["enum"] as JsonArray)?.FirstOrDefault() : null;

        private JsonNode? FirstExample(JsonNode? examples) =>
            (examples as JsonObject)?.Select(kv => Resolve(kv.Value)?["value"]).FirstOrDefault(v => v is not null);

        // ───────────── Bodies ─────────────

        private RequestBody BodyV3(JsonObject op, List<KeyValueEntry> headers)
        {
            if (Resolve(op["requestBody"]) is not JsonObject requestBody || requestBody["content"] is not JsonObject content || content.Count == 0)
                return new RequestBody();

            var mediaType = PickMediaType(content.Select(kv => kv.Key));
            var media = Resolve(content[mediaType]) as JsonObject;
            var schema = media?["schema"];
            var example = media?["example"] ?? FirstExample(media?["examples"]);
            return BuildBody(mediaType, schema, example, headers);
        }

        private RequestBody BodyV2(JsonObject op, List<JsonObject> parameters, List<KeyValueEntry> headers)
        {
            var consumes = (op["consumes"] ?? root["consumes"]) as JsonArray;
            var types = consumes?.Select(Str).OfType<string>().ToList() ?? [];

            if (parameters.FirstOrDefault(p => Str(p["in"]) == "body") is { } bodyParam)
            {
                var mediaType = types.Count == 0 ? "application/json" : PickMediaType(types);
                var example = (bodyParam["x-examples"] as JsonObject)?.Select(kv => kv.Value).FirstOrDefault();
                return BuildBody(mediaType, bodyParam["schema"], example, headers);
            }

            var formParams = parameters.Where(p => Str(p["in"]) == "formData").ToList();
            if (formParams.Count == 0)
                return new RequestBody();

            var multipart = types.Any(t => t.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)) || formParams.Any(p => Str(p["type"]) == "file");
            var fields = formParams.Select(p => new KeyValueEntry
            {
                Key = Str(p["name"]) ?? "",
                Value = Str(p["type"]) == "file" ? "" : ParameterValue(p),
                Enabled = p["required"]?.GetValueKind() == JsonValueKind.True,
                IsFile = multipart && Str(p["type"]) == "file",
                Description = OneLine(Str(p["description"])),
            }).ToList();
            return multipart
                ? new RequestBody { Mode = BodyMode.FormData, FormData = fields }
                : new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = fields };
        }

        private RequestBody BuildBody(string mediaType, JsonNode? schemaNode, JsonNode? example, List<KeyValueEntry> headers)
        {
            var type = mediaType.ToLowerInvariant();
            var schema = Resolve(schemaNode) as JsonObject;

            if (IsJson(type))
            {
                var sample = example?.DeepClone() ?? Sample(schemaNode, 0, []);
                if (type != "application/json")
                    headers.Add(new KeyValueEntry("Content-Type", mediaType));
                return new RequestBody
                {
                    Mode = BodyMode.Raw,
                    RawLanguage = RawLanguage.Json,
                    Raw = sample is null ? "" : sample.ToJsonString(Indented),
                };
            }

            if (type == "application/x-www-form-urlencoded" || type.StartsWith("multipart/", StringComparison.Ordinal))
            {
                var multipart = type.StartsWith("multipart/", StringComparison.Ordinal);
                var fields = new List<KeyValueEntry>();
                var required = RequiredSet(schema);
                foreach (var (propName, propNode) in Properties(schema))
                {
                    var prop = Resolve(propNode) as JsonObject;
                    if (prop?["readOnly"]?.GetValueKind() == JsonValueKind.True)
                        continue;
                    var isFile = multipart && IsBinary(prop);
                    var value = isFile ? "" : Sample(propNode, 1, []) switch
                    {
                        null => "",
                        JsonValue v => Str(v) ?? "",
                        var other => other.ToJsonString(),
                    };
                    fields.Add(new KeyValueEntry
                    {
                        Key = propName,
                        Value = value,
                        IsFile = isFile,
                        Enabled = required.Count == 0 || required.Contains(propName),
                        Description = OneLine(Str(prop?["description"])),
                    });
                }
                return multipart
                    ? new RequestBody { Mode = BodyMode.FormData, FormData = fields }
                    : new RequestBody { Mode = BodyMode.UrlEncoded, UrlEncoded = fields };
            }

            if (type.Contains("xml", StringComparison.Ordinal))
            {
                if (type != "application/xml")
                    headers.Add(new KeyValueEntry("Content-Type", mediaType));
                return new RequestBody { Mode = BodyMode.Raw, RawLanguage = RawLanguage.Xml, Raw = Str(example) ?? "" };
            }

            if (type.StartsWith("text/", StringComparison.Ordinal))
            {
                var language = type switch
                {
                    "text/html" => RawLanguage.Html,
                    "text/javascript" => RawLanguage.JavaScript,
                    _ => RawLanguage.Text,
                };
                if (type != "text/plain" && language == RawLanguage.Text)
                    headers.Add(new KeyValueEntry("Content-Type", mediaType));
                return new RequestBody { Mode = BodyMode.Raw, RawLanguage = language, Raw = Str(example) ?? "" };
            }

            // Anything else (octet-stream, images, pdf...) is sent as a file.
            if (type != "*/*")
                headers.Add(new KeyValueEntry("Content-Type", mediaType));
            return new RequestBody { Mode = BodyMode.Binary };
        }

        private static bool IsJson(string type) => type == "application/json" || type.EndsWith("+json", StringComparison.Ordinal) || type.Contains("/json", StringComparison.Ordinal);

        private static string PickMediaType(IEnumerable<string> types)
        {
            var list = types.ToList();
            return list.FirstOrDefault(t => t.Equals("application/json", StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(t => IsJson(t.ToLowerInvariant()))
                ?? list.FirstOrDefault(t => t.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(t => t.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
                ?? list[0];
        }

        private string? AcceptType(JsonObject op)
        {
            IEnumerable<string> types;
            if (isV2)
            {
                types = ((op["produces"] ?? root["produces"]) as JsonArray)?.Select(Str).OfType<string>() ?? [];
            }
            else
            {
                var responses = op["responses"] as JsonObject;
                var success = responses?.Where(kv => kv.Key.StartsWith('2')).Select(kv => kv.Value).FirstOrDefault()
                              ?? responses?["default"];
                types = (Resolve(success)?["content"] as JsonObject)?.Select(kv => kv.Key) ?? [];
            }
            var list = types.ToList();
            if (list.Count == 0)
                return null;
            var picked = PickMediaType(list);
            return picked == "*/*" ? null : picked;
        }

        // ───────────── Schemas → sample values ─────────────

        private JsonNode? Sample(JsonNode? node, int depth, HashSet<string> refs)
        {
            if (node is not JsonObject schema || depth > 12)
                return null;

            if (Str(schema["$ref"]) is { } reference)
            {
                if (!refs.Add(reference))
                    return null; // recursive schema
                try
                {
                    return Sample(Resolve(schema), depth, refs);
                }
                finally
                {
                    refs.Remove(reference);
                }
            }

            if (schema["example"] is { } example)
                return example.DeepClone();
            if (schema["examples"] is JsonArray { Count: > 0 } examples)
                return examples[0]?.DeepClone();
            if (schema["default"] is { } def)
                return def.DeepClone();
            if (schema["const"] is { } constant)
                return constant.DeepClone();
            if (schema["enum"] is JsonArray { Count: > 0 } values)
                return values[0]?.DeepClone();

            if (schema["allOf"] is JsonArray allOf)
            {
                var merged = new JsonObject();
                JsonNode? other = null;
                foreach (var part in allOf)
                {
                    switch (Sample(part, depth + 1, refs))
                    {
                        case JsonObject o:
                            MoveInto(merged, o);
                            break;
                        case { } x:
                            other ??= x;
                            break;
                    }
                }
                // allOf may also sit next to "properties".
                if (schema["properties"] is JsonObject)
                    MoveInto(merged, ObjectSample(schema, depth, refs));
                return merged.Count > 0 || other is null ? merged : other;
            }
            if ((schema["oneOf"] ?? schema["anyOf"]) is JsonArray { Count: > 0 } choices)
                return Sample(choices[0], depth + 1, refs);

            var type = schema["type"] switch
            {
                JsonArray types => types.Select(Str).FirstOrDefault(t => t is not null and not "null"),
                var t => Str(t),
            };
            type ??= schema["properties"] is not null || schema["additionalProperties"] is JsonObject ? "object"
                   : schema["items"] is not null ? "array"
                   : null;

            switch (type)
            {
                case "object":
                    return ObjectSample(schema, depth, refs);
                case "array":
                    var item = Sample(schema["items"], depth + 1, refs);
                    return item is null ? new JsonArray() : new JsonArray(item);
                case "integer":
                    return JsonValue.Create(Number(schema["minimum"]) is { } min ? (long)Math.Ceiling(min) : 0L);
                case "number":
                    return JsonValue.Create(Number(schema["minimum"]) ?? 0d);
                case "boolean":
                    return JsonValue.Create(true);
                case "string":
                    return JsonValue.Create(StringSample(Str(schema["format"])));
                default:
                    return null;
            }
        }

        private static void MoveInto(JsonObject target, JsonObject source)
        {
            foreach (var (k, v) in source.ToList())
            {
                source.Remove(k);
                target[k] = v;
            }
        }

        private JsonObject ObjectSample(JsonObject schema, int depth, HashSet<string> refs)
        {
            var obj = new JsonObject();
            foreach (var (name, prop) in schema["properties"] as JsonObject ?? [])
            {
                if ((Resolve(prop) as JsonObject)?["readOnly"]?.GetValueKind() == JsonValueKind.True)
                    continue;
                obj[name] = Sample(prop, depth + 1, refs);
            }
            if (obj.Count == 0 && schema["additionalProperties"] is JsonObject additional)
                obj["additionalProp1"] = Sample(additional, depth + 1, refs);
            return obj;
        }

        private static string StringSample(string? format) => format switch
        {
            "date-time" => "2024-01-01T00:00:00Z",
            "date" => "2024-01-01",
            "time" => "12:00:00",
            "uuid" => "3fa85f64-5717-4562-b3fc-2c963f66afa6",
            "email" => "user@example.com",
            "uri" or "url" => "https://example.com",
            "hostname" => "example.com",
            "ipv4" => "192.168.0.1",
            "ipv6" => "::1",
            "byte" => "c3RyaW5n",
            "binary" => "",
            _ => "string",
        };

        private IEnumerable<KeyValuePair<string, JsonNode?>> Properties(JsonObject? schema)
        {
            if (schema is null)
                yield break;
            foreach (var kv in schema["properties"] as JsonObject ?? [])
                yield return kv;
            foreach (var part in schema["allOf"] as JsonArray ?? [])
                foreach (var kv in Properties(Resolve(part) as JsonObject))
                    yield return kv;
        }

        private HashSet<string> RequiredSet(JsonObject? schema)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (schema is null)
                return set;
            foreach (var r in schema["required"] as JsonArray ?? [])
                if (Str(r) is { } s) set.Add(s);
            foreach (var part in schema["allOf"] as JsonArray ?? [])
                set.UnionWith(RequiredSet(Resolve(part) as JsonObject));
            return set;
        }

        private bool IsBinary(JsonObject? prop)
        {
            if (prop is null)
                return false;
            if (Str(prop["format"]) is "binary" or "base64" || Str(prop["contentMediaType"]) is not null || Str(prop["type"]) == "file")
                return true;
            return Str(prop["type"]) == "array" && IsBinary(Resolve(prop["items"]) as JsonObject);
        }

        private static double? Number(JsonNode? node) =>
            node is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;

        // ───────────── Security ─────────────

        private AuthConfig OperationAuth(JsonObject op)
        {
            if (op["security"] is not JsonArray)
                return new AuthConfig { Type = AuthType.Inherit };
            var auth = AuthFor(op["security"]) ?? new AuthConfig { Type = AuthType.None };
            return SameAuth(auth, _collectionAuth) ? new AuthConfig { Type = AuthType.Inherit } : auth;
        }

        /// <summary>Maps a security requirement list to an auth config: the first alternative we can express wins.</summary>
        private AuthConfig? AuthFor(JsonNode? security)
        {
            if (security is not JsonArray requirements)
                return null;
            foreach (var requirement in requirements.OfType<JsonObject>())
            {
                if (requirement.Count == 0)
                    return new AuthConfig { Type = AuthType.None }; // {} = anonymous access allowed
                foreach (var (schemeName, _) in requirement)
                {
                    if (SchemeAuth(schemeName) is { } auth)
                        return CloneAuth(auth);
                }
            }
            return null;
        }

        private AuthConfig? SchemeAuth(string schemeName)
        {
            if (_schemeCache.TryGetValue(schemeName, out var cached))
                return cached;

            var schemes = isV2 ? root["securityDefinitions"] : root["components"]?["securitySchemes"];
            var scheme = Resolve(schemes?[schemeName]) as JsonObject;
            AuthConfig? auth = null;
            switch (Str(scheme?["type"]))
            {
                case "http" when string.Equals(Str(scheme!["scheme"]), "bearer", StringComparison.OrdinalIgnoreCase):
                    auth = new AuthConfig { Type = AuthType.Bearer, BearerToken = Var("bearerToken", "Bearer token") };
                    break;
                case "http" when string.Equals(Str(scheme!["scheme"]), "basic", StringComparison.OrdinalIgnoreCase):
                case "basic":
                    auth = new AuthConfig { Type = AuthType.Basic, Username = Var("username", "Basic auth user"), Password = Var("password", "Basic auth password") };
                    break;
                case "apiKey" when Str(scheme!["in"]) is "header" or "query":
                    var varName = SafeVariableName(schemeName);
                    auth = new AuthConfig
                    {
                        Type = AuthType.ApiKey,
                        ApiKeyName = Str(scheme["name"]) ?? "X-API-Key",
                        ApiKeyValue = Var(varName, $"API key ({Str(scheme["name"])})"),
                        ApiKeyLocation = Str(scheme["in"]) == "query" ? ApiKeyLocation.Query : ApiKeyLocation.Header,
                    };
                    break;
                case "oauth2":
                case "openIdConnect":
                    auth = new AuthConfig { Type = AuthType.Bearer, BearerToken = Var("accessToken", "OAuth2 / OpenID Connect access token") };
                    break;
            }
            _schemeCache[schemeName] = auth;
            return auth;
        }

        private string Var(string name, string description)
        {
            if (!_variables.Any(v => v.Key == name))
                _variables.Add(new KeyValueEntry(name, "") { Description = description });
            return "{{" + name + "}}";
        }

        private static string SafeVariableName(string name)
        {
            var clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
            return clean.Length == 0 ? "apiKey" : clean;
        }

        // ───────────── $ref ─────────────

        /// <summary>Follows local "$ref" pointers (#/components/...). External references resolve to null.</summary>
        private JsonNode? Resolve(JsonNode? node)
        {
            for (var hops = 0; hops < 32 && node is JsonObject o && Str(o["$ref"]) is { } reference; hops++)
            {
                if (!reference.StartsWith("#/", StringComparison.Ordinal))
                    return null;
                JsonNode? current = root;
                foreach (var raw in reference[2..].Split('/'))
                {
                    var segment = Uri.UnescapeDataString(raw).Replace("~1", "/").Replace("~0", "~");
                    current = current is JsonObject obj ? obj[segment] : null;
                    if (current is null)
                        return null;
                }
                node = current;
            }
            return node;
        }
    }

    // ───────────── helpers ─────────────

    internal static bool SameAuth(AuthConfig a, AuthConfig b) =>
        JsonSerializer.Serialize(a, CoreJson.Default.AuthConfig) == JsonSerializer.Serialize(b, CoreJson.Default.AuthConfig);

    internal static AuthConfig CloneAuth(AuthConfig a) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(a, CoreJson.Default.AuthConfig), CoreJson.Default.AuthConfig)!;

    internal static KeyValueEntry CloneEntry(KeyValueEntry e) => new()
    {
        Key = e.Key,
        Value = e.Value,
        Enabled = e.Enabled,
        Description = e.Description,
        IsFile = e.IsFile,
    };

    private static string? OneLine(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        var line = s.Trim().Split('\n')[0].Trim();
        return line.Length > 120 ? line[..117] + "…" : line;
    }

    private static string? Str(JsonNode? node)
    {
        if (node is not JsonValue v)
            return null;
        return v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => v.ToJsonString(),
        };
    }
}
