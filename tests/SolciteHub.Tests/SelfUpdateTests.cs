using System.IO.Compression;
using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class SelfUpdateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-hub-update-").FullName;
    private static string Program => OperatingSystem.IsWindows() ? "SolciteHub.exe" : "SolciteHub";

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static EditorRelease Release(string version, bool hub = true) =>
        new(version, null, 0, DateTime.UtcNow, "", hub ? "https://example.invalid/hub.zip" : null);

    [Fact]
    public void OffersOnlyANewerReleaseThatHasAHub()
    {
        EditorRelease[] releases = [Release("0.1.0.10"), Release("0.1.0.9"), Release("0.1.0.11", hub: false)];
        Assert.Equal("0.1.0.10", SelfUpdate.Newer("0.1.0.9", releases)?.Version);
        Assert.Null(SelfUpdate.Newer("0.1.0.10", releases));
    }

    [Fact]
    public void ReadsTheHubPackageOfThisPlatform()
    {
        const string json = """
            [{"tag_name":"v0.1.0.5","draft":false,"published_at":"2026-01-01T00:00:00Z","assets":[
              {"name":"SolciteHub-linux-x64.zip","size":7,"browser_download_url":"https://x/hub.zip"},
              {"name":"SolciteEngine-Editor-linux-x64.zip","size":9,"browser_download_url":"https://x/editor.zip"}]}]
            """;
        var release = Assert.Single(Releases.Parse(json, "linux-x64"));
        Assert.Equal(("https://x/hub.zip", 7L, "https://x/editor.zip", 9L), (release.HubUrl, release.HubSize, release.DownloadUrl, release.Size));
    }

    [Fact]
    public void UnpacksAndTakesThePlaceOfTheOldHub()
    {
        string package = Path.Combine(_root, "package"), installed = Path.Combine(_root, "installed");
        Directory.CreateDirectory(package);
        Directory.CreateDirectory(installed);
        File.WriteAllText(Path.Combine(package, Program), "new");
        File.WriteAllText(Path.Combine(package, "LICENSE"), "licence");
        string zip = Path.Combine(_root, "hub.zip");
        ZipFile.CreateFromDirectory(package, zip);
        string unpacked = new SelfUpdate(new HubPaths(Path.Combine(_root, "local"))).Unpack(zip);

        string target = Path.Combine(installed, "MyHub");   // renamed by the user: it keeps its name
        File.WriteAllText(target, "old");
        SelfUpdate.Apply(Path.GetDirectoryName(unpacked)!, target);

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal("licence", File.ReadAllText(Path.Combine(installed, "LICENSE")));
        Assert.False(File.Exists(target + ".new"));
    }
}
