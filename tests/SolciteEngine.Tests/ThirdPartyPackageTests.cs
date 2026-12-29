using System.Text;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.UI;

namespace SolciteEngine.Tests;

public sealed class ThirdPartyPackageTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "solcite-3rd-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectPaths _paths;

    public ThirdPartyPackageTests() => _paths = ProjectPaths.Create(_folder, "Demo", out _)!;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PackageInfo Package(string license = "MIT", string repo = "owner/thing", string version = "1.0", string art = "", params string[] files) => new()
    {
        Repo = repo, Name = "Thing", Author = "Someone", Version = version, License = license, ArtLicense = art,
        Files = (files.Length > 0 ? files : new[] { "Scripts/Thing.cs" }).Select(f => new PackageFile(f, Encoding.UTF8.GetBytes(f + version))).ToList(),
    };

    [Theory]
    [InlineData("MIT", true)]
    [InlineData("apache-2.0", true)]
    [InlineData("BSD-2-Clause", true)]
    [InlineData("BSD-3-Clause", true)]
    [InlineData("Zlib", true)]
    [InlineData("GPL-3.0-only", false)]
    [InlineData("MIT OR GPL-3.0-only", false)]
    [InlineData("CC0-1.0", false)]
    [InlineData("", false)]
    public void CodeLicences(string license, bool accepted) => Assert.Equal(accepted, PackageRules.WhyRefused(Package(license)) == null);

    [Theory]
    [InlineData("CC0-1.0", true)]
    [InlineData("CC-BY-4.0", true)]
    [InlineData("CC-BY-SA-4.0", false)]
    [InlineData("CC-BY-NC-4.0", false)]
    [InlineData("MIT", true)]
    [InlineData("Apache-2.0", true)]
    [InlineData("BSD-3-Clause", true)]
    [InlineData("Zlib", true)]
    [InlineData("GPL-3.0-only", false)]
    [InlineData("", false)]
    public void ArtLicences(string license, bool accepted) =>
        Assert.Equal(accepted, PackageRules.WhyRefused(Package(license, files: "Textures/a.png")) == null);

    [Fact]
    public void CodeWithArtCanHaveOneLicenceOrTwo()
    {
        string[] both = { "Scripts/A.cs", "Textures/a.png" };
        Assert.Null(PackageRules.WhyRefused(Package("MIT", files: both)));
        Assert.Contains("art is under CC-BY-NC-4.0", PackageRules.WhyRefused(Package("MIT", art: "CC-BY-NC-4.0", files: both)));
        Assert.Contains("code is under CC0-1.0", PackageRules.WhyRefused(Package("CC0-1.0", files: both)));
        Assert.Null(PackageRules.WhyRefused(Package("MIT", art: "CC0-1.0", files: both)));
    }

    [Theory]
    [InlineData("../evil.cs")]
    [InlineData("/etc/evil.cs")]
    [InlineData("a\\..\\evil.cs")]
    [InlineData("C:/evil.cs")]
    [InlineData("Scripts/evil.dll")]
    [InlineData("solcite-package.json")]
    public void RefusesFilesAPackageMayNotCarry(string file)
    {
        Assert.False(ThirdPartyPackages.Install(Package(files: new[] { "Scripts/A.cs", file }), _paths).Success);
        Assert.False(Directory.Exists(_paths.ThirdParty));
    }

    [Fact]
    public void ARefusalSaysWhyAndInstallsNothing()
    {
        var result = ThirdPartyPackages.Install(Package("GPL-3.0-only"), _paths);
        Assert.False(result.Success);
        Assert.Contains("GPL-3.0-only", result.Message);
        Assert.Empty(ThirdPartyPackages.Installed(_paths));
    }

    [Fact]
    public void InstallUpdateRemove()
    {
        Assert.True(ThirdPartyPackages.Install(Package(files: new[] { "Scripts/A.cs", "Scripts/Old.cs", "Textures/a.png" }), _paths).Success);
        string folder = Path.Combine(_paths.Scripts, "Third-party", "thing"), script = Path.Combine(folder, "Scripts", "A.cs");
        string art = Path.Combine(_paths.ThirdParty, "thing", "Textures", "a.png");
        Assert.True(File.Exists(script));
        string identity = AssetDatabase.Read(art)!.Guid;

        Assert.True(ThirdPartyPackages.Install(Package(version: "1.1", files: new[] { "Scripts/A.cs", "Textures/a.png" }), _paths).Success);
        var installed = Assert.Single(ThirdPartyPackages.Installed(_paths));
        Assert.Equal("1.1", installed.Version);
        Assert.Equal("Scripts/A.cs1.1", File.ReadAllText(script));
        Assert.False(File.Exists(Path.Combine(folder, "Scripts", "Old.cs")));
        Assert.Equal(identity, AssetDatabase.Read(art)!.Guid);

        Assert.True(ThirdPartyPackages.Remove(installed, _paths).Success);
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(_paths.Scripts, "MyScript.cs")));
    }

    [Fact]
    public void NeverTakesAFolderThatIsNotItsOwn()
    {
        string mine = Path.Combine(_paths.ThirdParty, "thing", "mine.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "mine");
        Assert.False(ThirdPartyPackages.Install(Package(), _paths).Success);
        Assert.True(File.Exists(mine));

        Assert.True(ThirdPartyPackages.Install(Package(repo: "first/other"), _paths).Success);
        Assert.Contains("first/other", ThirdPartyPackages.Install(Package(repo: "second/other"), _paths).Message);

        var forged = new InstalledPackage { Repo = "x/y", Name = "x", Folder = _paths.Scripts };
        Assert.False(ThirdPartyPackages.Remove(forged, _paths).Success);
        Assert.True(Directory.Exists(_paths.Scripts));
    }

    [Theory]
    [InlineData("1.10", "1.9", true)]
    [InlineData("2", "1.9.9", true)]
    [InlineData("v1.0.0", "1.0", false)]
    [InlineData("1.0", "1.1", false)]
    [InlineData("beta", "alpha", true)]
    public void Newer(string available, string installed, bool newer) => Assert.Equal(newer, PackageRules.IsNewer(available, installed));

    [Fact]
    public void TheListShowsUpdatesAndPackagesInstalledByOthers()
    {
        ThirdPartyPackages.Install(Package(), _paths);
        ThirdPartyPackages.Install(Package(repo: "mate/extra", files: "Scripts/Extra.cs"), _paths);
        var rows = PackageRow.List(new[] { "owner/thing", "hub/unknown" }, r => r == "owner/thing" ? Package(version: "2.0") : null, ThirdPartyPackages.Installed(_paths));
        Assert.Equal(new[] { "owner/thing", "hub/unknown", "mate/extra" }, rows.Select(r => r.Repo));
        Assert.Equal(new[] { true, false, false }, rows.Select(r => r.HasUpdate));
        Assert.Equal(("unknown", "hub"), (rows[1].Name, rows[1].Author));
    }

    [Fact]
    public void MyPackagesReadsTheHubsFile()
    {
        string file = Path.Combine(_folder, "my-packages.json");
        File.WriteAllText(file, """[{"Repo":"a/one","AddedUtc":"2026-01-01T00:00:00Z"},{"Repo":"../bad","AddedUtc":"2026-01-01T00:00:00Z"},{"Repo":"b/two","AddedUtc":"2026-01-02T00:00:00Z"},null]""");
        Assert.Equal(new[] { "b/two", "a/one" }, MyPackages.Load(file));
        File.WriteAllText(file, "[{");
        Assert.Empty(MyPackages.Load(file));
    }

    [Fact]
    public void APackagesScriptCompiles()
    {
        var package = new PackageInfo
        {
            Repo = "owner/spin", Name = "Spin", Author = "Someone", Version = "1.0", License = "MIT",
            Files = new[] { new PackageFile("Scripts/Spin.cs", "public class Spin : Script { }\n"u8.ToArray()) },
        };
        Assert.True(ThirdPartyPackages.Install(package, _paths).Success);

        using var workspace = new ScriptWorkspace(_paths);
        var result = workspace.Compile();
        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Contains(workspace.Types, t => t.Name == "Spin");
    }

    [Fact]
    public void TheExportedGameHasItsCredits()
    {
        GenerateResult Export() => new GameExporter(new[] { new Scene() }, _paths, new UiCanvas()).Generate();
        string credits = Path.Combine(_paths.GeneratedGame, CreditsWriter.FileName);
        Export();
        Assert.False(File.Exists(credits));

        var withText = new PackageInfo
        {
            Repo = "owner/orbit", Name = "Orbit", Author = "Someone", Version = "1.2", License = "Zlib", ArtLicense = "CC-BY-4.0",
            Files = new[] { new PackageFile("LICENSE", "The licence text."u8.ToArray()), new PackageFile("Scripts/Orbit.cs", "public class Orbit : Script { }"u8.ToArray()),
                            new PackageFile("Textures/a.png", "x"u8.ToArray()) },
        };
        Assert.True(ThirdPartyPackages.Install(withText, _paths).Success);
        Assert.True(ThirdPartyPackages.Install(Package(files: "Scripts/Mit.cs"), _paths).Success);   // MIT without its text
        var result = Export();
        string text = File.ReadAllText(credits);
        Assert.Contains("Orbit 1.2, by Someone", text);
        Assert.Contains("The licence text.", text);
        Assert.Contains("Code: zlib License", text);
        Assert.Contains("https://creativecommons.org/licenses/by/4.0/", text);
        Assert.Contains(result.Warnings, w => w.StartsWith("Thing has no licence file"));

        foreach (var package in ThirdPartyPackages.Installed(_paths)) ThirdPartyPackages.Remove(package, _paths);
        Export();
        Assert.False(File.Exists(credits));
    }
}
