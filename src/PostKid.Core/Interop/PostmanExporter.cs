using System.Text.Json;
using System.Text.Json.Nodes;
using PostKid.Core.Models;

namespace PostKid.Core.Interop;

/// <summary>Exports collections / environments in Postman v2.1 format so they can be shared or opened elsewhere.</summary>
public static class PostmanExporter
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string ExportCollection(Collection collection, IReadOnlyList<CollectionItem> items)
    {
        var root = new JsonObject
        {
            ["info"] = new JsonObject
            {
                ["_postman_id"] = Guid.NewGuid().ToString(),
                ["name"] = collection.Name,
                ["description"] = collection.Description,
                ["schema"] = "https://schema.getpostman.com/json/collection/v2.1.0/collection.json",
            },
            ["item"] = ItemsOf(items, null),
        };
        if (WriteAuth(collection.Auth) is { } auth)
            root["auth"] = auth;
        if (collection.Variables.Count > 0)
            root["variable"] = KeyValues(collection.Variables, useEnabledFlag: false);
        return root.ToJsonString(Indented);
    }

    public static string ExportEnvironment(EnvironmentModel env)
    {
        var values = new JsonArray();
        foreach (var v in env.Variables.Where(v => !v.IsEmpty))
            values.Add(new JsonObject { ["key"] = v.Key, ["value"] = v.Value, ["enabled"] = v.Enabled });
        var root = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["name"] = env.Name,
            ["values"] = values,
            ["_postman_variable_scope"] = env.IsGlobal ? "globals" : "environment",
        };
        return root.ToJsonString(Indented);
    }

    private static JsonArray ItemsOf(IReadOnlyList<CollectionItem> all, string? parentId)
    {
        var array = new JsonArray();
        foreach (var item in all.Where(i => i.ParentId == parentId).OrderBy(i => i.SortOrder))
        {
            if (item.Kind == ItemKind.Folder)
                array.Add(new JsonObject { ["name"] = item.Name, ["item"] = ItemsOf(all, item.Id) });
            else if (item.Request is { } r)
                array.Add(new JsonObject { ["name"] = item.Name, ["request"] = WriteRequest(r) });
        }
        return array;
    }

    private static JsonObject WriteRequest(RequestDefinition r)
    {
        var url = new JsonObject { ["raw"] = r.Url };
        if (r.QueryParams.Count > 0)
            url["query"] = KeyValues(r.QueryParams, useEnabledFlag: false);

        var obj = new JsonObject
        {
            ["method"] = r.Method,
            ["header"] = KeyValues(r.Headers, useEnabledFlag: false),
            ["url"] = url,
        };
        if (!string.IsNullOrEmpty(r.Description))
            obj["description"] = r.Description;
        if (WriteAuth(r.Auth) is { } auth)
            obj["auth"] = auth;
        if (WriteBody(r.Body) is { } body)
            obj["body"] = body;
        return obj;
    }

    private static JsonObject? WriteBody(RequestBody b) => b.Mode switch
    {
        BodyMode.Raw => new JsonObject
        {
            ["mode"] = "raw",
            ["raw"] = b.Raw,
            ["options"] = new JsonObject { ["raw"] = new JsonObject { ["language"] = b.RawLanguage.ToString().ToLowerInvariant() } },
        },
        BodyMode.UrlEncoded => new JsonObject { ["mode"] = "urlencoded", ["urlencoded"] = KeyValues(b.UrlEncoded, useEnabledFlag: false) },
        BodyMode.FormData => new JsonObject
        {
            ["mode"] = "formdata",
            ["formdata"] = new JsonArray(b.FormData.Where(f => !f.IsEmpty).Select(f =>
            {
                var o = new JsonObject { ["key"] = f.Key, ["type"] = f.IsFile ? "file" : "text" };
                if (f.IsFile) o["src"] = f.Value; else o["value"] = f.Value;
                if (!f.Enabled) o["disabled"] = true;
                return (JsonNode)o;
            }).ToArray()),
        },
        BodyMode.Binary => new JsonObject { ["mode"] = "file", ["file"] = new JsonObject { ["src"] = b.BinaryFilePath } },
        _ => null,
    };

    private static JsonObject? WriteAuth(AuthConfig a)
    {
        static JsonArray P(params (string Key, string Value)[] items) =>
            new(items.Select(i => (JsonNode)new JsonObject { ["key"] = i.Key, ["value"] = i.Value, ["type"] = "string" }).ToArray());

        return a.Type switch
        {
            AuthType.None => new JsonObject { ["type"] = "noauth" },
            AuthType.Bearer => new JsonObject { ["type"] = "bearer", ["bearer"] = P(("token", a.BearerToken)) },
            AuthType.Basic => new JsonObject { ["type"] = "basic", ["basic"] = P(("username", a.Username), ("password", a.Password)) },
            AuthType.ApiKey => new JsonObject
            {
                ["type"] = "apikey",
                ["apikey"] = P(("key", a.ApiKeyName), ("value", a.ApiKeyValue), ("in", a.ApiKeyLocation == ApiKeyLocation.Query ? "query" : "header")),
            },
            _ => null, // Inherit = no auth block in Postman
        };
    }

    private static JsonArray KeyValues(IEnumerable<KeyValueEntry> entries, bool useEnabledFlag)
    {
        var array = new JsonArray();
        foreach (var e in entries.Where(e => !e.IsEmpty))
        {
            var o = new JsonObject { ["key"] = e.Key, ["value"] = e.Value };
            if (useEnabledFlag) o["enabled"] = e.Enabled;
            else if (!e.Enabled) o["disabled"] = true;
            if (!string.IsNullOrEmpty(e.Description)) o["description"] = e.Description;
            array.Add(o);
        }
        return array;
    }
}
