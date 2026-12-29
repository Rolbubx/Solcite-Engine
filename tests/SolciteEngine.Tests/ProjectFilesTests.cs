using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

/// <summary>The Project panel's one tree over the assets, the scripts and the shaders, and what moving in it does.</summary>
[Collection("ProjectAssets")]   // ModelCache's project folders are one for the whole process
public sealed class ProjectFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-files-").FullName;
    private readonly ProjectPaths _paths;
    private readonly ProjectFiles _files;

    public ProjectFilesTests()
    {
        _paths = ProjectPaths.Create(_root, "T", out _)!;
        _files = new ProjectFiles(_paths);
        ModelCache.ProjectRoot = _paths.Root;
        ModelCache.ProjectAssets = _paths.Assets;
    }

    public void Dispose()
    {
        ModelCache.ProjectRoot = ModelCache.ProjectAssets = ModelCache.ProjectGameAssets = null;
        Directory.Delete(_root, recursive: true);
    }

    private static string Write(string folder, string name, string text = "x")
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, name);
        File.WriteAllText(file, text);
        return file;
    }

    private ProjectFiles.Entry Entry(string name) => _files.Scan().Files.Single(f => f.Name == name);

    [Fact]
    public void ScriptsShadersAndAssetsShowInOneTree()
    {
        Write(_paths.Sounds, "beep.ogg");
        Write(_paths.CustomShaders, "Glow.shader");
        _files.CreateFolder("", "Enemy");
        Write(Path.Combine(_paths.Scripts, "Enemy"), "Chase.cs");
        Write(_paths.ScriptsOf("S_Level"), "Door.cs");

        var (folders, files) = _files.Scan();

        Assert.Contains("Enemy", folders);
        Assert.Equal("", files.Single(f => f.Name == "Glow.shader").Folder);
        Assert.Equal("", files.Single(f => f.Name == "Door.cs").Folder);
        Assert.Equal("Enemy", files.Single(f => f.Name == "Chase.cs").Folder);
        Assert.Equal("Sounds", files.Single(f => f.Name == "beep.ogg").Folder);
        Assert.DoesNotContain(files, f => f.Name.EndsWith(".reference") || f.Name.StartsWith('_'));
    }

    [Fact]
    public void AMovedAssetKeepsItsIdentityAndItsOldPathLeadsToIt()
    {
        string sound = Write(_paths.Sounds, "beep.ogg");
        AssetDatabase.Sync(_paths);
        string guid = AssetDatabase.Read(sound)!.Guid;
        _files.CreateFolder("", "Ui");

        _files.Move(Entry("beep.ogg"), "Ui");

        string moved = Path.Combine(_paths.Assets, "Ui", "beep.ogg");
        Assert.Equal(guid, AssetDatabase.Read(moved)!.Guid);
        Assert.False(File.Exists(AssetDatabase.ReferenceFileOf(sound)));
        Assert.Equal(moved, ModelCache.ResolvePath("Assets/Sounds/beep.ogg"));
        Assert.Equal(moved, ModelCache.ResolvePath(sound));
    }

    [Fact]
    public void AScriptAndAShaderStayInTheirOwnPlaceOnDisk()
    {
        Write(_paths.Scripts, "Spin.cs");
        Write(_paths.CustomShaders, "Glow.shader");
        _files.CreateFolder("", "Fx");

        _files.Move(Entry("Spin.cs"), "Fx");
        _files.Move(Entry("Glow.shader"), "Fx");

        Assert.True(File.Exists(Path.Combine(_paths.Scripts, "Fx", "Spin.cs")));
        Assert.True(File.Exists(Path.Combine(_paths.CustomShaders, "Fx", "Glow.shader")));
        Assert.All(_files.Scan().Files.Where(f => f.Name is "Spin.cs" or "Glow.shader"), f => Assert.Equal("Fx", f.Folder));
        using var scripts = new ScriptWorkspace(_paths);
        Assert.Contains(scripts.Files, f => Path.GetFileName(f) == "Spin.cs");
    }

    [Fact]
    public void RenamingAFolderTakesEveryKindOfFileAlong()
    {
        _files.CreateFolder("", "Old");
        Write(Path.Combine(_paths.Assets, "Old"), "a.png");
        Write(Path.Combine(_paths.Scripts, "Old"), "A.cs");

        _files.MoveFolder("Old", "New");

        var (folders, files) = _files.Scan();
        Assert.DoesNotContain("Old", folders);
        Assert.All(files.Where(f => f.Name is "a.png" or "A.cs"), f => Assert.Equal("New", f.Folder));
    }

    [Fact]
    public void AModelInAFolderOfItsOwnGoesWithItsTextures()
    {
        string folder = Path.Combine(_paths.Models, "tree");
        Write(folder, "tree.glb");
        Write(folder, "bark.png");
        _files.CreateFolder("", "Nature");

        _files.Move(Entry("tree.glb"), "Nature");

        Assert.True(File.Exists(Path.Combine(_paths.Assets, "Nature", "tree", "tree.glb")));
        Assert.True(File.Exists(Path.Combine(_paths.Assets, "Nature", "tree", "bark.png")));
    }

    [Fact]
    public void NothingIsOverwrittenAndTheSkyboxStays()
    {
        Write(_paths.Sounds, "a.ogg", "1");
        Write(_paths.Assets, "a.ogg", "2");
        Write(_paths.Skybox, "sky.png");

        Assert.Throws<IOException>(() => _files.Move(_files.Scan().Files.Single(f => f.Name == "a.ogg" && f.Folder == "Sounds"), ""));
        Assert.Throws<IOException>(() => _files.Move(Entry("sky.png"), ""));
        Assert.Throws<IOException>(() => _files.MoveFolder("Skybox", "Sky"));
        Assert.Equal("2", File.ReadAllText(Path.Combine(_paths.Assets, "a.ogg")));
    }

    [Fact]
    public void ADeletedFolderCanBeHadBackFromTheTrash()
    {
        _files.CreateFolder("", "Old");
        Write(Path.Combine(_paths.Scripts, "Old"), "A.cs", "class A {}");

        string trash = _files.Delete(null, "Old");

        Assert.DoesNotContain("Old", _files.Scan().Folders);
        Assert.Single(Directory.GetFiles(trash, "A.cs", SearchOption.AllDirectories));
    }

    [Fact]
    public void APrefabMovedOutOfPrefabsIsStillFound()
    {
        Write(Path.Combine(_paths.Assets, "Enemy"), "Ghost.prefab", "{}");
        var folders = Prefab.SearchFolders;
        folders.Add(_paths.Assets);
        try
        {
            Assert.Contains("Ghost", Prefab.Names);
            Assert.Equal(Path.Combine(_paths.Assets, "Enemy", "Ghost.prefab"), Prefab.FindFile("ghost"));
        }
        finally { folders.Remove(_paths.Assets); }
    }

    [Fact]
    public void AProjectFromBeforeShowsTheSameTree()
    {
        string old = Path.Combine(_root, "Old");
        Write(old, "infos.json", """{ "Name": "Old" }""");
        Write(Path.Combine(old, "assets", "Scripts"), "Spin.cs");
        Write(Path.Combine(old, "assets", "Shaders", "Custom"), "Glow.shader");
        Write(Path.Combine(old, "assets", "Textures"), "a.png");
        var project = ProjectPaths.Open(old, out _)!;

        var (folders, files) = new ProjectFiles(project).Scan();

        Assert.Equal(new[] { "Textures" }, folders);
        Assert.Equal(3, files.Count);
        Assert.Equal("", files.Single(f => f.Name == "Spin.cs").Folder);
    }

    [Fact]
    public void ARenamedNameIsReplacedInAPrefab()
    {
        var prefab = JsonNode.Parse("""{ "root": { "shader": "Glow", "children": [ { "Shader": "Other" } ] } }""")!;

        Assert.True(MapEditor.ReplaceString(prefab, "Shader", "Glow", "Shine"));

        Assert.Equal("Shine", prefab["root"]!["shader"]!.ToString());
        Assert.Equal("Other", prefab["root"]!["children"]![0]!["Shader"]!.ToString());
    }
}
