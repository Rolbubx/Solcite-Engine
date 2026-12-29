using System.IO.Compression;
using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

public sealed class PackageTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "solcite-pkg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private ProjectPaths NewProject()
    {
        var paths = ProjectPaths.Create(_folder, "Demo", out var error);
        Assert.True(paths != null, error);
        return paths!;
    }

    private string MakePackage(string name, params (string path, string text)[] files)
    {
        string zip = Path.Combine(_folder, $"SolcitePackage_{name}.zip");
        Directory.CreateDirectory(_folder);
        File.Delete(zip);
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var (path, text) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(path).Open());
            writer.Write(text);
        }
        return zip;
    }

    [Fact]
    public void IsPackageFile_NeedsThePrefixAndAZipExtension()
    {
        Assert.True(PackageImporter.IsPackageFile("/x/SolcitePackage_Water.zip"));
        Assert.True(PackageImporter.IsPackageFile("SolcitePackage_Water.solcitepackage"));
        Assert.False(PackageImporter.IsPackageFile("Water.zip"));
        Assert.False(PackageImporter.IsPackageFile("SolcitePackage_.zip"));
        Assert.Equal("Water2", PackageImporter.NameOf("SolcitePackage_Water 2.zip"));
    }

    private static ThirdPartyPackages.Result Install(string zip, ProjectPaths paths)
    {
        var (package, message) = PackageImporter.Read(zip);
        Assert.True(package != null, message);
        return ThirdPartyPackages.Install(package!, paths);
    }

    private static string In(string root, string package, string file) => Path.Combine(root, "Third-party", package, file);

    [Fact]
    public void Install_PutsEachKindOfFileInThePackagesFolder()
    {
        var paths = NewProject();
        var zip = MakePackage("Fx", ("Scripts/Wobble.cs", "// script"), ("Shaders/Glow.shader", "// shader"),
            ("Textures/sub/a.png", "x"), ("evil.dll", "x"));

        var (package, message) = PackageImporter.Read(zip);
        Assert.Contains("1 file(s)", message);
        var result = ThirdPartyPackages.Install(package!, paths);

        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(In(paths.Scripts, "Fx", "Scripts/Wobble.cs")));
        Assert.True(File.Exists(In(paths.CustomShaders, "Fx", "Shaders/Glow.shader")));
        Assert.True(File.Exists(In(paths.Assets, "Fx", "Textures/sub/a.png")));
        Assert.False(File.Exists(In(paths.Assets, "Fx", "evil.dll")));
        Assert.Equal("Fx", Assert.Single(ThirdPartyPackages.Installed(paths)).Name);
    }

    [Fact]
    public void Install_RefusesAScriptTheProjectAlreadyHas()
    {
        var paths = NewProject();
        File.WriteAllText(Path.Combine(paths.Scripts, "Mine.cs"), "mine");

        var result = Install(MakePackage("A", ("Scripts/Mine.cs", "theirs")), paths);

        Assert.False(result.Success);
        Assert.Contains("Mine.cs", result.Message);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(paths.Scripts, "Mine.cs")));
        Assert.Empty(ThirdPartyPackages.Installed(paths));
    }

    [Fact]
    public void Update_KeepsTheVersionBeforeInTheTrash_AndRemoveTakesEverythingOut()
    {
        var paths = NewProject();
        Assert.True(Install(MakePackage("A", ("Scripts/Own.cs", "v1"), ("Scripts/Old.cs", "old")), paths).Success);
        File.WriteAllText(In(paths.Scripts, "A", "Scripts/Own.cs"), "my change");

        var update = Install(MakePackage("A", ("Scripts/Own.cs", "v2")), paths);

        Assert.True(update.Success, update.Message);
        Assert.Equal("v2", File.ReadAllText(In(paths.Scripts, "A", "Scripts/Own.cs")));
        Assert.False(File.Exists(In(paths.Scripts, "A", "Scripts/Old.cs")));
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(paths.Root, "backups"), "Own.cs", SearchOption.AllDirectories),
            f => File.ReadAllText(f) == "my change");

        var removed = ThirdPartyPackages.Remove(Assert.Single(ThirdPartyPackages.Installed(paths)), paths);
        Assert.True(removed.Success, removed.Message);
        Assert.False(Directory.Exists(In(paths.Assets, "A", "")));
        Assert.False(Directory.Exists(In(paths.Scripts, "A", "")));
        Assert.Empty(ThirdPartyPackages.Installed(paths));
    }

    [Fact]
    public void AnOldInstall_IsListed_AndCanBeRemoved()
    {
        var paths = NewProject();
        File.WriteAllText(Path.Combine(paths.Scripts, "Emitter.cs"), "old");
        Directory.CreateDirectory(Path.Combine(paths.Root, "packages"));
        File.WriteAllText(Path.Combine(paths.Root, "packages", "Fx.json"), """{ "Name": "Fx", "Files": ["Scripts/Emitter.cs", "../../outside.txt"] }""");

        Assert.False(Install(MakePackage("Fx", ("Scripts/Emitter.cs", "new")), paths).Success);
        var old = Assert.Single(ThirdPartyPackages.Installed(paths));
        Assert.True(ThirdPartyPackages.Remove(old, paths).Success);

        Assert.False(File.Exists(Path.Combine(paths.Scripts, "Emitter.cs")));
        Assert.Empty(ThirdPartyPackages.Installed(paths));
        Assert.True(Install(MakePackage("Fx", ("Scripts/Emitter.cs", "new")), paths).Success);
    }

    [Fact]
    public void Export_ThenInstallElsewhere_KeepsEveryKindOfFile_AndItsPaths()
    {
        var paths = NewProject();
        void Write(string root, string file, string text)
        {
            string full = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Write(paths.Scripts, "Weapons/Gun.cs", "class Gun { string s = \"Assets/Weapons/shot.wav\"; string o = \"Assets/Other/x.png\"; }");
        Write(paths.CustomShaders, "Weapons/Flash.shader", "// flash");
        Write(paths.Assets, "Weapons/shot.wav", "wav");
        Write(paths.Assets, "Other/x.png", "png");

        var export = PackageExporter.Export(paths, "Weapons", "Weapons");

        Assert.True(export.Success, export.Message);
        Assert.Contains("Assets/Other/x.png", Assert.Single(export.Warnings!));
        var other = ProjectPaths.Create(Path.Combine(_folder, "other"), "Other", out _)!;
        Assert.True(Install(export.File, other).Success);
        Assert.True(File.Exists(In(other.Assets, "Weapons", "shot.wav")));
        Assert.True(File.Exists(In(other.CustomShaders, "Weapons", "Flash.shader")));
        string script = File.ReadAllText(In(other.Scripts, "Weapons", "Gun.cs"));
        Assert.Contains("\"Assets/Third-party/Weapons/shot.wav\"", script);
        Assert.Contains("\"Assets/Other/x.png\"", script);

        Assert.True(PackageExporter.Export(paths, "Weapons", "Weapons").Success);
        Assert.Equal("1.1", PackageImporter.Read(export.File).Package!.Version);
    }

    [Fact]
    public void Read_LeavesOutPathsThatEscapeTheProject()
    {
        NewProject();
        var (package, _) = PackageImporter.Read(MakePackage("Bad", ("Models/../../../escape.fbx", "x")));
        Assert.Null(package);
    }

    [Fact]
    public void ASecondDownload_IsTheSamePackage() => Assert.Equal("Water", PackageImporter.NameOf("SolcitePackage_Water (1).zip"));
}

/// <summary>The shipped packages (packages-src/*) must stay valid.</summary>
public class ShippedPackageTests
{
    private static string Source(string package)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "packages-src", package))) return Path.Combine(dir.FullName, "packages-src", package);
        throw new DirectoryNotFoundException(package);
    }

    [Theory]
    [InlineData("Particle")]
    [InlineData("ParticleSmoke")]
    public void ParticleShaders_Parse(string name)
    {
        string file = Path.Combine(Source("Particles"), "Shaders", name + ".shader");
        var shader = SolciteEngine.Core.ShaderLibrary.Parse(name, file, File.ReadAllText(file), out var error);
        Assert.Null(error);
        Assert.NotNull(shader);
    }

    [Fact]
    public void ParticlesPackage_InstallsItsScriptAndShaders()
    {
        string folder = Path.Combine(Path.GetTempPath(), "solcite-pp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = SolciteEngine.Editor.ProjectPaths.Create(folder, "P", out _)!;
            var zip = Path.Combine(Source("Particles"), "..", "SolcitePackage_Particles.zip");
            var (package, message) = SolciteEngine.Editor.PackageImporter.Read(zip);
            Assert.True(package != null, message);
            var result = SolciteEngine.Editor.ThirdPartyPackages.Install(package!, paths);
            Assert.True(result.Success, result.Message);
            Assert.True(File.Exists(Path.Combine(paths.Scripts, "Third-party", "Particles", "Scripts", "ParticleEmitter.cs")));
            Assert.True(File.Exists(Path.Combine(paths.CustomShaders, "Third-party", "Particles", "Shaders", "ParticleSmoke.shader")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
