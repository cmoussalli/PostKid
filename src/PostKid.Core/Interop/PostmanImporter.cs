using System.Text.Json.Nodes;
using PostKid.Core.Models;

namespace PostKid.Core.Interop;

public sealed record ImportedCollection(Collection Collection, List<CollectionItem> Items);

/// <summary>Imports Postman v2.0 / v2.1 collection exports and Postman environment exports.</summary>
public static class PostmanImporter
{
    public static bool LooksLikeEnvironment(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject;
        return root is not null && root["values"] is JsonArray && root["info"] is null;
    }

    public static ImportedCollection ImportCollection(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Not a JSON object.");
        // Some exports wrap the collection: { "collection": { ... } }
        if (root["collection"] is JsonObject wrapped)
            root = wrapped;

        var info = root["info"] as JsonObject ?? throw new FormatException("Missing \"info\" – is this a Postman collection export?");
        var schema = Str(info["schema"]);
        if (schema is not null && !schema.Contains("v2.", StringComparison.Ordinal))
            throw new FormatException("Only Postman collection format v2.0 / v2.1 is supported.");

        var collection = new Collection
        {
            Name = Str(info["name"]) ?? "Imported collection",
            Description = Description(info["description"]),
            Variables = ReadKeyValues(root["variable"] as JsonArray, valueKey: "value"),
            Auth = ReadAuth(root["auth"]) ?? new AuthConfig { Type = AuthType.None },
        };

        var items = new List<CollectionItem>();
        ReadItems(root["item"] as JsonArray, collection.Id, null, items);
        return new ImportedCollection(collection, items);
    }

    public static EnvironmentModel ImportEnvironment(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Not a JSON object.");
        return new EnvironmentModel
        {
            Name = Str(root["name"]) ?? "Imported environment",
            Variables = ReadKeyValues(root["values"] as JsonArray, valueKey: "value"),
        };
    }

    private static void ReadItems(JsonArray? array, string collectionId, string? parentId, List<CollectionItem> output)
    {
        if (array is null)
            return;
        var order = 0;
        foreach (var node in array.OfType<JsonObject>())
        {
            var name = Str(node["name"]) ?? "Untitled";
            if (node["item"] is JsonArray children)
            {
                var folder = new CollectionItem
                {
                    CollectionId = collectionId,
                    ParentId = parentId,
                    Kind = ItemKind.Folder,
                    Name = name,
                    SortOrder = order++,
                };
                output.Add(folder);
                ReadItems(children, collectionId, folder.Id, output);
            }
            else if (node["request"] is { } request)
            {
                output.Add(new CollectionItem
                {
                    CollectionId = collectionId,
                    ParentId = parentId,
                    Kind = ItemKind.Request,
                    Name = name,
                    SortOrder = order++,
                    Request = ReadRequest(request),
                });
            }
        }
    }

    private static RequestDefinition ReadRequest(JsonNode node)
    {
        // A request may be just a URL string.
        if (node is JsonValue)
            return new RequestDefinition { Url = Str(node) ?? "" };

        var obj = (JsonObject)node;
        var def = new RequestDefinition
        {
            Method = (Str(obj["method"]) ?? "GET").ToUpperInvariant(),
            Description = Description(obj["description"]),
            Headers = ReadKeyValues(obj["header"] as JsonArray, valueKey: "value"),
            Auth = ReadAuth(obj["auth"]) ?? new AuthConfig { Type = AuthType.Inherit },
        };

        switch (obj["url"])
        {
            case JsonObject url:
                var raw = Str(url["raw"]) ?? "";
                var query = ReadKeyValues(url["query"] as JsonArray, valueKey: "value");
                def.QueryParams = query.Count > 0 ? query : Http.UrlHelper.ParseQuery(Http.UrlHelper.Split(raw).Query);
                // raw contains every param, including disabled ones – rebuild from the enabled set.
                def.Url = query.Count > 0 ? Http.UrlHelper.WithQuery(raw, def.QueryParams) : raw;
                break;
            case JsonValue v:
                def.Url = Str(v) ?? "";
                def.QueryParams = Http.UrlHelper.ParseQuery(Http.UrlHelper.Split(def.Url).Query);
                break;
        }

        if (obj["body"] is JsonObject body)
            def.Body = ReadBody(body);

        return def;
    }

    private static RequestBody ReadBody(JsonObject body)
    {
        var result = new RequestBody();
        if (body["disabled"]?.GetValueKind() == System.Text.Json.JsonValueKind.True)
            return result;

        switch (Str(body["mode"]))
        {
            case "raw":
                result.Mode = BodyMode.Raw;
                result.Raw = Str(body["raw"]) ?? "";
                var language = Str(body["options"]?["raw"]?["language"]);
                result.RawLanguage = language switch
                {
                    "json" => RawLanguage.Json,
                    "xml" => RawLanguage.Xml,
                    "html" => RawLanguage.Html,
                    "javascript" => RawLanguage.JavaScript,
                    "text" => RawLanguage.Text,
                    _ => LooksLikeJson(result.Raw) ? RawLanguage.Json : RawLanguage.Text,
                };
                break;
            case "urlencoded":
                result.Mode = BodyMode.UrlEncoded;
                result.UrlEncoded = ReadKeyValues(body["urlencoded"] as JsonArray, valueKey: "value");
                break;
            case "formdata":
                result.Mode = BodyMode.FormData;
                foreach (var f in (body["formdata"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var isFile = Str(f["type"]) == "file";
                    var src = f["src"] switch
                    {
                        JsonArray a => a.Count > 0 ? Str(a[0]) : null,
                        var s => Str(s),
                    };
                    result.FormData.Add(new KeyValueEntry
                    {
                        Key = Str(f["key"]) ?? "",
                        Value = isFile ? src ?? "" : Str(f["value"]) ?? "",
                        IsFile = isFile,
                        Enabled = !IsTrue(f["disabled"]),
                        Description = Description(f["description"]),
                    });
                }
                break;
            case "file":
                result.Mode = BodyMode.Binary;
                result.BinaryFilePath = Str(body["file"]?["src"]);
                break;
            case "graphql":
                // Represent GraphQL as a raw JSON body – it is what goes over the wire.
                result.Mode = BodyMode.Raw;
                result.RawLanguage = RawLanguage.Json;
                var gql = new JsonObject
                {
                    ["query"] = Str(body["graphql"]?["query"]) ?? "",
                };
                var vars = Str(body["graphql"]?["variables"]);
                if (!string.IsNullOrWhiteSpace(vars))
                {
                    try { gql["variables"] = JsonNode.Parse(vars); } catch (System.Text.Json.JsonException) { }
                }
                result.Raw = gql.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                break;
        }
        return result;
    }

    private static AuthConfig? ReadAuth(JsonNode? node)
    {
        if (node is not JsonObject auth)
            return null;

        string? Param(string type, string key)
        {
            var section = auth[type];
            if (section is JsonArray array)
            {
                return array.OfType<JsonObject>().FirstOrDefault(p => Str(p["key"]) == key) is { } p ? Str(p["value"]) : null;
            }
            // v2.0 used an object: { "bearer": { "token": "..." } }
            return section is JsonObject o ? Str(o[key]) : null;
        }

        return Str(auth["type"]) switch
        {
            "noauth" => new AuthConfig { Type = AuthType.None },
            "bearer" => new AuthConfig { Type = AuthType.Bearer, BearerToken = Param("bearer", "token") ?? "" },
            "basic" => new AuthConfig
            {
                Type = AuthType.Basic,
                Username = Param("basic", "username") ?? "",
                Password = Param("basic", "password") ?? "",
            },
            "apikey" => new AuthConfig
            {
                Type = AuthType.ApiKey,
                ApiKeyName = Param("apikey", "key") ?? "X-API-Key",
                ApiKeyValue = Param("apikey", "value") ?? "",
                ApiKeyLocation = Param("apikey", "in") == "query" ? ApiKeyLocation.Query : ApiKeyLocation.Header,
            },
            // Unsupported schemes (oauth2, digest, aws...) fall back to inherit so nothing breaks silently.
            _ => null,
        };
    }

    private static List<KeyValueEntry> ReadKeyValues(JsonArray? array, string valueKey)
    {
        var list = new List<KeyValueEntry>();
        if (array is null)
            return list;
        foreach (var o in array.OfType<JsonObject>())
        {
            var enabled = o["enabled"] is { } en ? en.GetValueKind() != System.Text.Json.JsonValueKind.False : !IsTrue(o["disabled"]);
            list.Add(new KeyValueEntry
            {
                Key = Str(o["key"]) ?? "",
                Value = Str(o[valueKey]) ?? "",
                Enabled = enabled,
                Description = Description(o["description"]),
            });
        }
        return list;
    }

    private static string? Description(JsonNode? node) => node switch
    {
        JsonObject o => Str(o["content"]),
        _ => Str(node),
    };

    private static bool IsTrue(JsonNode? node) => node?.GetValueKind() == System.Text.Json.JsonValueKind.True;

    private static bool LooksLikeJson(string s)
    {
        var t = s.TrimStart();
        return t.StartsWith('{') || t.StartsWith('[');
    }

    private static string? Str(JsonNode? node)
    {
        if (node is not JsonValue v)
            return null;
        return v.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => v.GetValue<string>(),
            System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => null,
            _ => v.ToJsonString(),
        };
    }
}
