using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class ReleaseChannelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-channels-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static EditorRelease Release(string version, bool prerelease = false) =>
        new(version, "u", 1, DateTime.UtcNow, "s", "h", 1, prerelease);

    [Theory]
    [InlineData("0.2.0", false, ReleaseChannel.Stable)]
    [InlineData("0.2.0", true, ReleaseChannel.Beta)]
    [InlineData("0.2.0-beta.1", false, ReleaseChannel.Beta)]
    [InlineData("0.2.0-RC1", true, ReleaseChannel.ReleaseCandidate)]
    [InlineData("0.2.0-alpha", false, ReleaseChannel.Alpha)]
    [InlineData("0.2.0-whatever", false, ReleaseChannel.Beta)]
    [InlineData("0.2.0+abc-def", false, ReleaseChannel.Stable)]
    public void ReadsTheType(string version, bool prerelease, ReleaseChannel channel) =>
        Assert.Equal(channel, ReleaseChannels.Of(version, prerelease));

    [Fact]
    public void ReadsThePreReleaseTickAndOrdersBetasBeforeTheirRelease()
    {
        static string Json(string tag, bool pre) =>
            $$"""{"tag_name":"{{tag}}","draft":false,"prerelease":{{(pre ? "true" : "false")}},"published_at":"2026-01-01T00:00:00Z","assets":[]}""";
        var releases = Releases.Parse($"[{Json("v0.2.0-beta.2", true)},{Json("v0.2.0", false)},{Json("v0.2.0-beta.10", true)},{Json("v0.1.0", true)}]", "linux-x64");

        Assert.Equal(new[] { "0.2.0", "0.2.0-beta.10", "0.2.0-beta.2", "0.1.0" }, releases.Select(r => r.Version));
        Assert.Equal(ReleaseChannel.Beta, releases[3].Channel);
    }

    [Fact]
    public void NeverUpdatesToABeta()
    {
        var installs = new List<EditorInstall> { new("a", "0.1.0", InstallSource.Hub) };
        var releases = new[] { Release("0.3.0-beta.1"), Release("0.2.5", prerelease: true), Release("0.2.0") };

        Assert.Equal("0.2.0", EditorInstalls.Update(installs, releases)?.Version);
        Assert.Equal("0.2.0", SelfUpdate.Newer("0.1.0", releases)?.Version);
        Assert.Equal("0.2.0", SelfUpdate.Newer("0.2.0-beta.1", releases)?.Version);
        Assert.Null(SelfUpdate.Newer("0.2.0", releases));
    }

    [Fact]
    public void ABetaBesideTheStableOneIsKeptByTheUpdate()
    {
        var beta = new EditorInstall("b", "0.3.0-beta.1", InstallSource.Hub, ReleaseChannel.Beta);
        var stable = new EditorInstall("s", "0.1.0", InstallSource.Hub);
        var installs = new List<EditorInstall> { beta, stable };

        Assert.Equal("0.2.0", EditorInstalls.Update(installs, new[] { Release("0.2.0") })?.Version);
        Assert.Equal(stable, EditorInstalls.Replaced(installs));
        Assert.Equal(stable, new EditorInstalls(new HubPaths(_root), new HubState()).Pick(installs, null));
        // With only the beta installed, its finished version replaces it
        Assert.Equal("0.3.0", EditorInstalls.Update(new[] { beta }, new[] { Release("0.3.0") })?.Version);
    }

    [Fact]
    public void AnInstalledBetaKeepsItsTypeOffline()
    {
        var paths = new HubPaths(Path.Combine(_root, "local"));
        string partial = Path.Combine(_root, "partial");
        Directory.CreateDirectory(partial);
        Directory.CreateDirectory(paths.Editors);
        File.WriteAllText(Path.Combine(partial, EditorInstalls.ExecutableName), "");

        new Releases(paths).Finish(partial, "0.2.0", ReleaseChannel.Beta);

        var install = Assert.Single(new EditorInstalls(paths, new HubState()).Find(), i => i.Source == InstallSource.Hub);
        Assert.Equal(("0.2.0", ReleaseChannel.Beta), (install.Version, install.Channel));
    }
}
