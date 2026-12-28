using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class ReleaseDetailsTests
{
    private static EditorRelease Release(string version, bool prerelease = false) =>
        new(version, null, 0, DateTime.UtcNow, $"https://github.com/x/y/archive/refs/tags/v{version}.zip", Prerelease: prerelease);

    [Fact]
    public void KnowsItsTag() => Assert.Equal("v0.1.0.78", Release("0.1.0.78").Tag);

    [Fact]
    public void ComparesAStableVersionWithTheStableOneBefore()
    {
        var all = new[] { Release("0.1.0"), Release("0.2.0-beta.1"), Release("0.2.0"), Release("0.3.0") };
        Assert.Equal("0.1.0", ReleaseDetails.Previous(all[2] with { Version = "0.2.0" }, [all[0], all[3]])!.Version);
        Assert.Equal("0.2.0-beta.1", ReleaseDetails.Previous(Release("0.2.0-beta.2"), all)!.Version);
        Assert.Null(ReleaseDetails.Previous(all[0], all));
    }

    [Fact]
    public void TakesTheListOfTheReleaseNotes()
    {
        Assert.Equal(new[] { "Faster shadows", "A fix" }, ReleaseDetails.Items(
            "## What's Changed\r\n* **Faster** shadows by @someone in https://github.com/x/y/pull/1\r\n- A [fix](https://example.com)\r\n"));
        Assert.Empty(ReleaseDetails.Items("**Full Changelog**: https://github.com/x/y/compare/v1...v2"));
    }

    [Fact]
    public void TakesTheCommitsNewestFirstWithoutMerges()
    {
        const string json = """
            {"commits":[{"commit":{"message":"First\n\nDetails"},"parents":[{}]},
                        {"commit":{"message":"Merge main"},"parents":[{},{}]},
                        {"commit":{"message":"Second"},"parents":[{}]}]}
            """;
        Assert.Equal(new[] { "Second", "First" }, ReleaseDetails.Commits(json));
    }

    [Fact]
    public void CountsTheNewsItLeavesOut()
    {
        var news = ReleaseDetails.Short(["a", "b", "c", "d", "e", "f", "g"]);
        Assert.Equal((5, 2), (news.Lines.Count, news.More));
    }

    [Fact]
    public void CountsOnlyTheSourceItUnpacks()
    {
        const string json = """
            {"truncated":false,"tree":[{"path":"LICENSE","type":"blob","size":10},{"path":"SolciteEngine","type":"tree"},
              {"path":"SolciteEngine/a.cs","type":"blob","size":200},{"path":"site/big.png","type":"blob","size":9000}]}
            """;
        Assert.Equal(210, ReleaseDetails.SourceSize(json));
    }
}
