using PostKid.Core.Updates;

namespace PostKid.Core.Tests;

public class UpdateCheckerTests
{
    private const string Release = """
        {
          "tag_name": "v1.2.0",
          "name": "PostKid 1.2.0",
          "html_url": "https://github.com/cmoussalli/PostKid/releases/tag/v1.2.0",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-20T10:00:00Z",
          "body": "What's new",
          "assets": [
            { "name": "checksums.txt", "browser_download_url": "https://example.com/checksums.txt" },
            { "name": "PostKid-Setup-1.2.0-x64.exe", "browser_download_url": "https://example.com/PostKid-Setup-1.2.0-x64.exe" }
          ]
        }
        """;

    [Theory]
    [InlineData("1.2", 1, 2, 0)]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("V2.0.1-beta.1", 2, 0, 1)]
    [InlineData("1.0.0.0", 1, 0, 0)]
    [InlineData("3", 3, 0, 0)]
    [InlineData("1.4.2+abc123", 1, 4, 2)]
    public void Parses_versions(string text, int major, int minor, int build)
    {
        Assert.True(UpdateChecker.TryParseVersion(text, out var v));
        Assert.Equal(new Version(major, minor, build, 0), v);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData(null)]
    public void Rejects_non_versions(string? text) => Assert.False(UpdateChecker.TryParseVersion(text, out _));

    [Fact]
    public void Reads_a_release_and_picks_the_setup()
    {
        var r = UpdateChecker.Parse(Release)!;
        Assert.Equal(new Version(1, 2, 0, 0), r.Version);
        Assert.Equal("PostKid 1.2.0", r.Name);
        Assert.Equal("https://example.com/PostKid-Setup-1.2.0-x64.exe", r.DownloadUrl);
        Assert.Equal("https://github.com/cmoussalli/PostKid/releases/tag/v1.2.0", r.PageUrl);
        Assert.Equal("What's new", r.Notes);
    }

    [Theory]
    [InlineData("1.1", true)]
    [InlineData("1.1.9", true)]
    [InlineData("1.2", false)]
    [InlineData("1.2.0.0", false)]
    [InlineData("1.3.0", false)]
    public void Compares_with_the_running_version(string current, bool newer) =>
        Assert.Equal(newer, UpdateChecker.IsNewer(UpdateChecker.Parse(Release)!, current));

    [Fact]
    public void Ignores_drafts_prereleases_and_odd_tags()
    {
        Assert.Null(UpdateChecker.Parse(Release.Replace("\"prerelease\": false", "\"prerelease\": true")));
        Assert.Null(UpdateChecker.Parse(Release.Replace("\"draft\": false", "\"draft\": true")));
        Assert.Null(UpdateChecker.Parse(Release.Replace("\"tag_name\": \"v1.2.0\"", "\"tag_name\": \"nightly\"")));
    }

    [Fact]
    public void Release_without_a_setup_falls_back_to_its_page()
    {
        var r = UpdateChecker.Parse("""{ "tag_name": "1.5", "html_url": "https://x/y", "assets": [] }""")!;
        Assert.Null(r.DownloadUrl);
        Assert.Equal("1.5", r.Name);
        Assert.Equal("1.5.0", UpdateChecker.Display(r.Version));
    }
}
