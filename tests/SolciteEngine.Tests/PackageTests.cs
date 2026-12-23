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

    [Fact]
    public void Install_PutsScriptsShadersAndAssetsInTheirFolders()
    {
        var paths = NewProject();
        var package = MakePackage("Fx",
            ("Scripts/Wobble.cs", "// script"), ("Shaders/Glow.shader", "// shader"),
            ("Textures/sub/a.png", "x"), ("readme.txt", "ignored: no folder"), ("Scripts/evil.dll", "x"));

        var result = PackageImporter.Install(package, paths);

        Assert.True(result.Success, result.Message);
        Assert.True(result.ScriptsChanged && result.ShadersChanged);
        Assert.True(File.Exists(Path.Combine(paths.Scripts, "Wobble.cs")));
        Assert.True(File.Exists(Path.Combine(paths.CustomShaders, "Glow.shader")));
        Assert.True(File.Exists(Path.Combine(paths.Textures, "sub", "a.png")));
        Assert.False(File.Exists(Path.Combine(paths.Scripts, "evil.dll")));
        Assert.Single(PackageImporter.Installed(paths));
    }

    [Fact]
    public void Install_NeverOverwritesProjectFiles_ButUpdatesItsOwn()
    {
        var paths = NewProject();
        Directory.CreateDirectory(paths.Scripts);
        File.WriteAllText(Path.Combine(paths.Scripts, "Mine.cs"), "mine");

        PackageImporter.Install(MakePackage("A", ("Scripts/Mine.cs", "theirs"), ("Scripts/Own.cs", "v1")), paths);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(paths.Scripts, "Mine.cs")));

        PackageImporter.Install(MakePackage("A", ("Scripts/Own.cs", "v2")), paths);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(paths.Scripts, "Own.cs")));
    }

    [Fact]
    public void Install_RefusesPathsThatEscapeTheProject()
    {
        var paths = NewProject();
        var result = PackageImporter.Install(MakePackage("Bad", ("Models/../../../escape.fbx", "x")), paths);
        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(_folder, "escape.fbx")));
    }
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
            var result = SolciteEngine.Editor.PackageImporter.Install(zip, paths);
            Assert.True(result.Success, result.Message);
            Assert.Equal(3, result.Installed);
            Assert.True(File.Exists(Path.Combine(paths.Scripts, "ParticleEmitter.cs")));
            Assert.True(File.Exists(Path.Combine(paths.CustomShaders, "ParticleSmoke.shader")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
