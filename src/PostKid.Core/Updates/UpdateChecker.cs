using System.Net.Http.Headers;
using System.Text.Json;

namespace PostKid.Core.Updates;

/// <summary>A published PostKid release, as described by the GitHub Releases API.</summary>
/// <param name="Version">Version parsed from the tag ("v1.2.0" → 1.2.0).</param>
/// <param name="PageUrl">The release page (notes and every download).</param>
/// <param name="DownloadUrl">The Windows setup attached to the release, if any.</param>
public sealed record ReleaseInfo(Version Version, string Tag, string Name, string PageUrl, string? DownloadUrl, string? Notes, DateTimeOffset? PublishedAt);

/// <summary>
/// Looks up the latest PostKid release on GitHub. Drafts and pre-releases are never returned
/// (the "latest" endpoint skips them). No account or token is used, and nothing but the request
/// itself is sent.
/// </summary>
public static class UpdateChecker
{
    public const string Repository = "cmoussalli/PostKid";
    public const string ReleasesPage = $"https://github.com/{Repository}/releases";
    public static readonly Uri LatestReleaseApi = new($"https://api.github.com/repos/{Repository}/releases/latest");

    /// <summary>Returns the latest release, or null when there is none yet (404).</summary>
    /// <exception cref="HttpRequestException">Network failure or an unexpected status.</exception>
    public static async Task<ReleaseInfo?> GetLatestAsync(HttpClient http, string currentVersion, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        // GitHub requires a User-Agent; it only names the app and its version.
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("PostKid", Sanitize(currentVersion)));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Parse(json);
    }

    /// <summary>Reads a GitHub release object. Returns null if its tag is not a version.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (Bool(root, "draft") || Bool(root, "prerelease"))
            return null;

        var tag = Str(root, "tag_name") ?? "";
        if (!TryParseVersion(tag, out var version))
            return null;

        string? download = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var urls = assets.EnumerateArray()
                .Select(a => (Name: Str(a, "name") ?? "", Url: Str(a, "browser_download_url")))
                .Where(a => a.Url is not null && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                .ToList();
            download = (urls.FirstOrDefault(a => a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase)).Url) ?? urls.FirstOrDefault().Url;
        }

        DateTimeOffset? published = DateTimeOffset.TryParse(Str(root, "published_at"), out var p) ? p : null;
        return new ReleaseInfo(version, tag, Str(root, "name") is { Length: > 0 } n ? n : tag,
            Str(root, "html_url") ?? ReleasesPage, download, Str(root, "body"), published);
    }

    /// <summary>
    /// Parses "1.2", "v1.2.3", "1.2.3-beta+5" or an assembly version "1.2.3.0" into a version with
    /// at least three parts (so 1.2 equals 1.2.0). A pre-release suffix is ignored.
    /// </summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var s = text.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];
        var cut = s.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0)
            s = s[..cut];
        if (!Version.TryParse(s.Contains('.') ? s : s + ".0", out var parsed))
            return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    /// <summary>True when <paramref name="latest"/> is newer than the running version.</summary>
    public static bool IsNewer(ReleaseInfo latest, string currentVersion) =>
        TryParseVersion(currentVersion, out var current) && latest.Version > current;

    /// <summary>"1.2.0" for display: three parts, or four when the revision is set.</summary>
    public static string Display(Version v) => v.Revision > 0 ? v.ToString(4) : v.ToString(3);

    private static string Sanitize(string version) =>
        TryParseVersion(version, out var v) ? Display(v) : "0.0.0";

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
