using System.Text;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.Scripting;
using SolciteEngine.UI;

namespace SolciteEngine.Tests;

/// <summary>A project's scenes: one encrypted file per object, and nothing of them readable in the project or the game.</summary>
[Collection("ProjectAssets")]   // ModelCache's project folders are one for the whole process
public sealed class EncryptedProjectTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-secure-").FullName;
    private readonly ProjectPaths _paths;
    private readonly Func<string, Type?> _resolver = Prefab.ScriptTypeResolver;

    public EncryptedProjectTests()
    {
        Prefab.ScriptTypeResolver = name => typeof(Script).Assembly.GetType(name);
        Mesh.Headless = true;
        _paths = ProjectPaths.Create(_root, "T", out _)!;
        Use(_paths);
    }

    public void Dispose()
    {
        Prefab.ScriptTypeResolver = _resolver;
        ModelCache.ProjectRoot = ModelCache.ProjectAssets = ModelCache.ProjectGameAssets = null;
        Directory.Delete(_root, recursive: true);
    }

    private static void Use(ProjectPaths paths)
    {
        ModelCache.ProjectRoot = paths.Root;
        ModelCache.ProjectAssets = paths.Assets;
        ModelCache.ProjectGameAssets = Path.Combine(paths.GeneratedGame, "Assets");
    }

    private static GameObject Cube(string name) => new(Utils.Primitives.Cube(1f)) { Name = name };

    private static Scene Level(string name = "My Scene")
    {
        var scene = new Scene { Simulate = false, Name = name };
        var parent = Cube("Cube");
        parent.Position = new Vector3(1f, 2f, 3f);
        parent.AddChild(Cube("Child"));
        scene.Add(parent);
        scene.Add(Cube("Cube"));
        scene.AddLight(new PointLight(Vector3.One, Color4.Red, 4f, 9f) { Name = "Lamp", Follow = parent.Children[0] });
        var terrain = new Terrain(20f, 20f, 8);
        terrain.Sculpt(TerrainBrush.Raise, Vector3.Zero, 5f, 2f, 0.5f);
        scene.Add(terrain);
        return scene;
    }

    private void Save(params Scene[] scenes)
    {
        using var ui = new UiCanvas();
        new GameExporter(scenes, _paths, ui).Generate();
    }

    private Scene Open(string name = "S_MyScene")
    {
        var (_, read) = SceneStore.Load(_paths);
        var scene = new Scene { Simulate = false };
        SceneFile.Build(scene, read(name), reportMissing: false);
        return scene;
    }

    private Dictionary<string, byte[]> Files() => Directory.GetFiles(_paths.Scenes, "*.solcite", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(_paths.Scenes, f).Replace('\\', '/'), File.ReadAllBytes);

    [Fact]
    public void ANewProjectHasTheNewFoldersAndAKey()
    {
        Assert.False(_paths.IsLegacy);
        foreach (var folder in new[] { "S_Assets/Models", "S_Scene/S_Shared/S_Scripts/S_Source", "S_Engine/Shaders", "S_Engine/BuildSource",
                     "S_Project_Settings/S_Editor", "S_Project_Settings/S_VCS", "S_Project_Settings/S_Other" })
            Assert.True(Directory.Exists(Path.Combine(_paths.Root, folder)), folder);
        var key = ProjectKeys.Load(_paths);
        Assert.NotNull(key);
        Assert.DoesNotContain(ProjectKeys.ToText(key!), File.ReadAllText(Path.Combine(_paths.Root, "infos.json")));
        Assert.Null(ProjectKeys.Import(_paths, ProjectKeys.ToText(key!)));
        Assert.NotNull(ProjectKeys.Import(_paths, ProjectKeys.ToText(SecureFile.NewKey())));
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void EachObjectHasAnEncryptedFileAndComesBack()
    {
        var saved = Level();
        Save(saved);

        var files = Files();
        Assert.Equal(new[]
        {
            "S_MyScene/S_Actor/S_A_Child.solcite", "S_MyScene/S_Actor/S_A_Cube.solcite", "S_MyScene/S_Actor/S_A_Cube_2.solcite",
            "S_MyScene/S_MyScene.solcite", "S_MyScene/S_Objects/S_O_Lamp.solcite", "S_MyScene/S_Objects/S_O_terrains.solcite",
        }, files.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(files.Values, bytes => Assert.True(SecureFile.IsEncrypted(bytes)));
        foreach (var file in Directory.GetFiles(Path.Combine(_paths.GeneratedGame, "Assets"), "*", SearchOption.AllDirectories))
            Assert.True(SecureFile.IsEncrypted(File.ReadAllBytes(file)), file);

        var scene = Open();
        Assert.Equal(new[] { "Cube", "Cube" }, scene.Roots.Where(r => r.Name == "Cube").Select(r => r.Name));
        var parent = scene.Roots.First(r => r.Name == "Cube");
        Assert.Equal(new Vector3(1f, 2f, 3f), parent.Position);
        Assert.Equal("Child", Assert.Single(parent.Children).Name);
        Assert.Same(parent.Children[0], Assert.Single(scene.PointLights).Follow);
        Assert.Equal(SceneIds.Of(saved.Roots[0]), SceneIds.Of(parent));
        Assert.Single(scene.Terrains);
    }

    private static string Text(Dictionary<string, byte[]> files) => string.Join("\n", files.OrderBy(f => f.Key, StringComparer.Ordinal)
        .Select(f => f.Key + "\n" + Encoding.UTF8.GetString(SecureFile.Decrypt(f.Value, f.Key))));

    [Fact]
    public void OnlyTheFilesOfWhatChangedAreWritten()
    {
        var scene = Level();
        Save(scene);
        var before = Files();

        var opened = Open();
        opened.Name = "My Scene";
        Save(opened);
        Assert.Equal(Text(before), Text(Files()));

        opened.Roots.First(r => r.Name == "Cube").Position = Vector3.UnitY;
        opened.Add(Cube("New"));
        Save(opened);
        var after = Files();
        Assert.Equal(new[] { "S_MyScene/S_Actor/S_A_Cube.solcite", "S_MyScene/S_Actor/S_A_New.solcite" },
            after.Where(f => !before.TryGetValue(f.Key, out var old) || !old.SequenceEqual(f.Value)).Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void ARenamedSceneTakesItsScriptsAndADeletedOneLeavesThem()
    {
        var first = Level("First");
        var second = Level("Second");
        Save(first, second);
        File.WriteAllText(Path.Combine(_paths.ScriptsOf("S_First"), "A.cs"), "public class A : Script { }");
        File.WriteAllText(Path.Combine(_paths.ScriptsOf("S_Second"), "B.cs"), "public class B : Script { }");

        first.Name = "Intro";
        Save(first);

        Assert.True(File.Exists(Path.Combine(_paths.ScriptsOf("S_Intro"), "A.cs")));
        Assert.True(File.Exists(Path.Combine(_paths.Scripts, "B.cs")));
        Assert.False(Directory.Exists(Path.Combine(_paths.Scenes, "S_First")));
        Assert.False(Directory.Exists(Path.Combine(_paths.Scenes, "S_Second")));
    }

    [Fact]
    public void AnAssetIsFoundByItsGuidAfterItMoved()
    {
        string sound = Path.Combine(_paths.Sounds, "beep.ogg");
        File.WriteAllText(sound, "beep");
        AssetDatabase.Sync(_paths);
        var scene = new Scene { Simulate = false, Name = "My Scene" };
        scene.Add(new Sound("Assets/Sounds/beep.ogg") { Name = "Beep" });
        Save(scene);

        string moved = Path.Combine(_paths.Sounds, "ui", "click.ogg");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(sound, moved);
        File.Move(AssetDatabase.ReferenceFileOf(sound), AssetDatabase.ReferenceFileOf(moved));

        Assert.Equal("Assets/Sounds/ui/click.ogg", Assert.Single(Open().Sounds).File);
    }

    [Fact]
    public void AnAssetFromElsewhereIsCopiedIntoTheProject()
    {
        string outside = Path.Combine(_root, "far.ogg");
        File.WriteAllText(outside, "far");
        var scene = new Scene { Simulate = false, Name = "My Scene" };
        scene.Add(new Sound(outside) { Name = "Far" });
        Save(scene);
        Assert.Equal("Assets/Imported/Sounds/far.ogg", Assert.Single(Open().Sounds).File);
    }

    [Fact]
    public void AFileThatWasChangedOrAnotherKeyIsRefused()
    {
        Save(Level());
        string file = Path.Combine(_paths.Scenes, "S_MyScene", "S_Actor", "S_A_Cube.solcite");
        var bytes = File.ReadAllBytes(file);
        bytes[^1] ^= 1;
        File.WriteAllBytes(file, bytes);
        Assert.Contains("damaged", Assert.Throws<SceneFileException>(() => Open()).Message);
        File.WriteAllBytes(file, SecureFile.Encrypt(Encoding.UTF8.GetBytes("{}"), SecureFile.NewKey()) is var other && SecureFile.IsEncrypted(other)
            ? new byte[] { (byte)'S', (byte)'O', (byte)'L', (byte)'E', (byte)'N', (byte)'C', 0, 1 }.Concat(new byte[40]).ToArray() : other);
        Assert.Contains("key", Assert.Throws<SceneFileException>(() => Open()).Message);
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void AProjectFromBeforeIsConverted()
    {
        // As an older editor left it
        string root = Path.Combine(_root, "Project-Old");
        Directory.CreateDirectory(Path.Combine(root, "assets", "Scripts"));
        Directory.CreateDirectory(Path.Combine(root, "assets", "Sounds"));
        File.WriteAllText(Path.Combine(root, "infos.json"), "{\"Name\":\"Old\"}");
        File.WriteAllText(Path.Combine(root, "assets", "Scripts", "Mine.cs"), "public class Mine : Script { }");
        File.WriteAllText(Path.Combine(root, "assets", "Sounds", "beep.ogg"), "beep");
        var old = ProjectPaths.Open(root, out _)!;
        Assert.True(old.IsLegacy);
        Use(old);
        var level = Level();
        level.Add(new Sound("Assets/Sounds/beep.ogg") { Name = "Beep" });
        using (var ui = new UiCanvas()) new GameExporter(new[] { level }, old, ui).Generate();

        var converted = ProjectConverter.Convert(old, out string message);

        Assert.True(converted != null, message);
        Assert.False(converted!.IsLegacy);
        Use(converted);
        Assert.False(Directory.Exists(Path.Combine(root, "assets")));
        Assert.False(Directory.Exists(Path.Combine(root, "generated-game")));
        Assert.True(File.Exists(Path.Combine(converted.Scripts, "Mine.cs")));
        var (_, read) = SceneStore.Load(converted);
        var scene = new Scene { Simulate = false };
        SceneFile.Build(scene, read("S_MyScene"), reportMissing: false);
        Assert.Equal("Assets/Sounds/beep.ogg", Assert.Single(scene.Sounds).File);
        Assert.False(Directory.Exists(Path.Combine(converted.Assets, "Imported")));
        Assert.Single(Directory.GetDirectories(Path.Combine(root, "backups")));
        Assert.Contains("S_Engine/BuildSource/", File.ReadAllText(Path.Combine(root, ".gitignore")));
    }

    [Fact]
    public void TheLauncherAsksAboutAProjectToConvertOrWithoutItsKey()
    {
        Assert.False(ProjectLauncher.HasQuestion(_paths));
        string root = Path.Combine(_root, "Project-Before");
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(root, "infos.json"), "{}");
        Assert.True(ProjectLauncher.HasQuestion(ProjectPaths.Open(root, out _)!));
        // The key of another computer
        File.WriteAllText(Path.Combine(_paths.Root, "infos.json"), "{\"KeyId\": \"0123456789abcdef\"}");
        Assert.True(ProjectLauncher.HasQuestion(_paths));
    }
}
