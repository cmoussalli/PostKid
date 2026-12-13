using System.Text;
using PostKid.Core.Models;

namespace PostKid.Core.Http;

/// <summary>
/// Keeps the URL text and the query-param table in sync. Values are kept exactly as
/// typed (no decoding / encoding) – escaping happens once, when the request is sent.
/// </summary>
public static class UrlHelper
{
    public static (string BaseUrl, string Query, string Fragment) Split(string? url)
    {
        url ??= "";
        var fragment = "";
        var hash = url.IndexOf('#');
        if (hash >= 0)
        {
            fragment = url[(hash + 1)..];
            url = url[..hash];
        }

        var q = url.IndexOf('?');
        return q < 0 ? (url, "", fragment) : (url[..q], url[(q + 1)..], fragment);
    }

    public static List<KeyValueEntry> ParseQuery(string? query)
    {
        var result = new List<KeyValueEntry>();
        if (string.IsNullOrEmpty(query))
            return result;

        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0)
                continue;
            var eq = part.IndexOf('=');
            result.Add(eq < 0 ? new KeyValueEntry(part, "") : new KeyValueEntry(part[..eq], part[(eq + 1)..]));
        }
        return result;
    }

    public static string BuildQuery(IEnumerable<KeyValueEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            if (!e.Enabled || e.IsEmpty)
                continue;
            if (sb.Length > 0)
                sb.Append('&');
            sb.Append(e.Key);
            if (e.Value.Length > 0)
                sb.Append('=').Append(e.Value);
        }
        return sb.ToString();
    }

    /// <summary>Rewrites the query portion of <paramref name="url"/> from the enabled entries.</summary>
    public static string WithQuery(string? url, IEnumerable<KeyValueEntry> entries)
    {
        var (baseUrl, _, fragment) = Split(url);
        var query = BuildQuery(entries);
        var sb = new StringBuilder(baseUrl);
        if (query.Length > 0)
            sb.Append('?').Append(query);
        if (fragment.Length > 0)
            sb.Append('#').Append(fragment);
        return sb.ToString();
    }

    /// <summary>
    /// Merges the params parsed from a freshly edited URL with the existing table:
    /// enabled rows are replaced by what the URL says, disabled rows are kept at their position.
    /// </summary>
    public static List<KeyValueEntry> MergeFromUrl(string? url, IReadOnlyList<KeyValueEntry> existing)
    {
        var parsed = ParseQuery(Split(url).Query);
        var result = new List<KeyValueEntry>(parsed.Count + existing.Count);
        var parsedIndex = 0;

        foreach (var row in existing)
        {
            if (row.IsEmpty)
                continue;
            if (!row.Enabled)
            {
                result.Add(row);
                continue;
            }
            if (parsedIndex < parsed.Count)
            {
                var p = parsed[parsedIndex++];
                result.Add(new KeyValueEntry(p.Key, p.Value) { Description = row.Description });
            }
        }

        for (; parsedIndex < parsed.Count; parsedIndex++)
            result.Add(parsed[parsedIndex]);

        return result;
    }

    /// <summary>Adds http:// when the user omitted the scheme (like most API clients do).</summary>
    public static string EnsureScheme(string url)
    {
        url = url.Trim();
        if (url.Length == 0)
            return url;
        return url.Contains("://", StringComparison.Ordinal) ? url : "http://" + url;
    }
}
