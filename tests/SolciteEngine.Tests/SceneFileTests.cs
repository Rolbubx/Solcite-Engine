using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Fluid;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.Scripting;
using SolciteEngine.UI;

namespace SolciteEngine.Tests;

/// <summary>Scene files: what is saved comes back, and nothing is lost when scripts change or files are missing.</summary>
[Collection("ProjectAssets")]   // ModelCache's project folders are one for the whole process
public sealed class SceneFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("solcite-scene-").FullName;
    private readonly ProjectPaths _paths;
    private readonly List<string> _warnings = new();

    private readonly Func<string, Type?> _resolver = Prefab.ScriptTypeResolver;

    public SceneFileTests()
    {
        // As in the editor when it opens a project: only the engine's own scripts are there yet
        Prefab.ScriptTypeResolver = name => typeof(Script).Assembly.GetType(name);
        Mesh.Headless = true;
        _paths = ProjectPaths.Create(_root, "T", out _)!;
        ModelCache.ProjectRoot = _paths.Root;
        ModelCache.ProjectGameAssets = Path.Combine(_paths.GeneratedGame, "Assets");
    }

    public void Dispose()
    {
        Prefab.ScriptTypeResolver = _resolver;
        ModelCache.ProjectRoot = ModelCache.ProjectGameAssets = null;
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>What Save writes for the scene; its data files go where the reader looks for them.</summary>
    private string Write(Scene scene)
    {
        using var ui = new UiCanvas();
        var assets = new AssetShipper(ModelCache.ProjectGameAssets!, _paths, _warnings);
        return SceneWriter.ToText(SceneWriter.Write(new ExportContext(scene, _paths, ui, assets, _warnings)));
    }

    private Scene Read(string text)
    {
        string file = Path.Combine(_root, "test.scene");
        File.WriteAllText(file, text);
        var scene = new Scene { Simulate = false };
        SceneFile.Build(scene, SceneFile.Read(file), reportMissing: false);
        return scene;
    }

    private static Scene With(params GameObject[] objects)
    {
        var scene = new Scene { Simulate = false };
        scene.Add(objects);
        return scene;
    }

    /// <summary>A copy is another object, with an identity of its own.</summary>
    private static string WithoutGuids(string text) => System.Text.RegularExpressions.Regex.Replace(text, "\"guid\": \"[0-9a-f]+\"", "");

    private static GameObject Cube(string name = "Cube") => new(Utils.Primitives.Cube(1f)) { Name = name };

    private Type Compile(string code, string name = "Door")
    {
        File.WriteAllText(Path.Combine(_paths.Scripts, "Door.cs"), code);
        using var scripts = new ScriptWorkspace(_paths);
        var result = scripts.Compile();
        Assert.True(result.Success, string.Join("\n", result.Errors));
        return scripts.Types.Single(t => t.Name == name);
    }

    private int Reattach(Scene scene, string code)
    {
        File.WriteAllText(Path.Combine(_paths.Scripts, "Door.cs"), code);
        using var scripts = new ScriptWorkspace(_paths);
        Assert.True(scripts.Compile().Success);
        return scripts.ReattachScripts(scene);
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void EverythingInASceneComesBack()
    {
        var scene = new Scene { Simulate = false, CustomCollisions = true, Fog = 0.002f, PuddleLevel = -1f, Gravity = new Vector3(0f, -3f, 0f) };
        scene.Sun = new Sun { TimeOfDay = 15.5f, Intensity = 2.2f };
        scene.Rain = new Rain { Intensity = 0.3f };
        scene.Wind.Strength = 0.9f;
        scene.AmbientColor = new Color4(0.1f, 0.2f, 0.3f, 1f);
        scene.Skybox = new Skybox(new PhysicalSky { Brightness = 12f, AutoAmbient = false, Clouds = new CloudLayer() }) { TopColor = Color4.Red };
        scene.Skybox.CustomShader = new ScreenShaderUse("Toon") { Enabled = false };
        scene.Skybox.CustomShader.Set("Bands", 4f);
        scene.Volume.Set("Bloom", "Intensity", 0.8f);
        scene.Volume.Set("ToneMapping", "Operator", ToneMapLike.Second);
        scene.Volume.AddScreenShader("PS1").Set("Tint", new Vector3(1f, 0f, 0.5f));

        var parent = Cube("Père \"1\"");
        parent.Position = new Vector3(1.1f, 2.2f, 3.3f);
        parent.EulerAngles = new Vector3(10f, 270f, 5f);
        parent.Scale = new Vector3(1f, 2f, 1f);
        parent.Tag = "crate";
        parent.PrefabName = "Crate";
        parent.Collision = CollisionMode.None;
        parent.CastShadow = false;
        parent.CastReflection = true;
        parent.Material.Color = Color4.Blue;
        parent.Material.Roughness = 0.25f;
        parent.SetShader("Glow");
        parent.SetShaderParam("Speed", 3f);
        parent.Foliage = new FoliageSway { Flutter = 0.7f };
        parent.AddScript(new Rigidbody { Mass = 7f });
        var child = new GameObject(new Mesh(Utils.Primitives.Sphere(1f, 8).Vertices, Utils.Primitives.Sphere(1f, 8).Indices)) { Name = "Baked" };
        parent.AddChild(child);
        scene.Add(parent);
        scene.Add(Cube("Père \"1\""));   // same name: what follows the first one must still follow the first one

        var terrain = new Terrain(20f, 30f, 16);
        terrain.Object.Position = new Vector3(0f, -2f, 0f);
        terrain.Object.Tag = "sol";
        terrain.Sculpt(TerrainBrush.Raise, Vector3.Zero, 5f, 2f, 0.5f);
        scene.Add(terrain);
        scene.Grass = new GrassLayer { WindStrength = 0.9f, Height = 0.8f };
        scene.Grass.UseSceneWind = true;
        scene.Grass.Add(default, 0.5f);

        scene.Add(new Water(1f, 2f, 3f, 40f, 50f) { Name = "Lac", WaveHeight = 0.5f });
        var fluid = new FluidVolume(1f, -2f, 3f, 8f, 6f, 0.5f) { Name = "Rivière", Damping = 0.4f };
        fluid.Sources.Add(new FluidSource { Rate = -0.7f });
        fluid.AddWater(new Vector3(1f, 0f, 3f), 5f, 1f);
        scene.Add(fluid);

        scene.AddLight(new PointLight(new Vector3(1f, 2f, 3f), Color4.Red, 4f, 9f) { Name = "Lampe", CastShadow = true, Follow = child, FollowOffset = Vector3.UnitY });
        scene.AddLight(new SpotLight(Vector3.One, new Vector3(0f, -1f, 0f)) { Name = "Spot", InnerAngle = 11f });
        scene.ReflectionProbes.Add(new ReflectionProbe(Vector3.One) { Radius = 4f });
        scene.IrradianceVolumes.Add(new IrradianceVolume(Vector3.One) { Spacing = 3f });
        scene.Add(new Sound("Assets/Sounds/none.ogg") { Name = "Bruit", Volume = 0.4f, Follow = parent });

        string text = Write(scene);
        var copy = Read(text);

        Assert.Equal(text, Write(copy));   // the whole file, so every setting in it
        Assert.True(copy.CustomCollisions);
        Assert.Equal(15.5f, copy.Sun!.TimeOfDay);
        Assert.Equal(12f, copy.Skybox!.Physical!.Brightness);
        Assert.False(copy.Skybox.Physical.AutoAmbient);
        Assert.Equal(4f, copy.Skybox.CustomShader!.Values["Bands"].X);
        Assert.Equal(0.8f, copy.Volume.Get("Bloom", "Intensity"));

        Assert.Equal(3, copy.Roots.Count);
        var again = copy.Roots.First(r => r.Children.Count > 0);
        Assert.Equal(parent.Name, again.Name);
        Assert.Equal(parent.Position, again.Position);
        Assert.Equal(parent.EulerAngles, again.EulerAngles);
        Assert.Equal(CollisionMode.None, again.OwnCollision);
        Assert.False(again.CastShadow);
        Assert.Equal(7f, again.GetScript<Rigidbody>()!.Mass);
        Assert.Equal(child.Model.Parts[0].Mesh.Vertices, again.Children[0].Model.Parts[0].Mesh.Vertices);
        Assert.Same(again.Children[0], copy.PointLights[0].Follow);
        Assert.Same(again, copy.Sounds[0].Follow);

        Assert.Equal(terrain.ExportHeights(), copy.Terrains[0].ExportHeights());
        Assert.Equal("sol", copy.Terrains[0].Object.Tag);
        Assert.True(copy.Grass!.UseSceneWind);
        Assert.Equal(0.9f, copy.Grass.WindStrength);
        Assert.Equal(1, copy.Grass.Count);
        Assert.Equal(5.0, copy.Fluids[0].TotalVolume, 0.01);
        Assert.Equal(-0.7f, copy.Fluids[0].Sources[0].Rate);
        Assert.Equal(new Vector3(1f, 2f, 3f), copy.Waters[0].Position);
        Assert.Equal(50f, copy.Waters[0].Depth);
    }

    private enum ToneMapLike { First, Second }

    [Fact]
    public void EveryShapeOfTheEditorIsSavedByItsRecipe()
    {
        foreach (var mesh in new[] { Utils.Primitives.Cube(1.5f), Utils.Primitives.Plane(4f, 3f, 2), Utils.Primitives.Sphere(0.5f, 12), Utils.Primitives.Cylinder(),
                     Utils.Primitives.Cone(), Utils.Primitives.Capsule(), Utils.Primitives.Torus() })
        {
            string text = Write(With(new GameObject(mesh)));
            Assert.Contains("\"primitive\"", text);
            Assert.Equal(mesh.Vertices, Read(text).Roots[0].Model.Parts[0].Mesh.Vertices);
        }
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void ARenamedFieldKeepsItsValueAndTheRestOfTheLevel()
    {
        var cube = Cube();
        cube.AddScript(Compile("public class Door : Script { public float Speed = 1f; public int Key = 0; }"));
        ParameterAccess.TrySet(cube.Scripts[0], "Speed", 5f);
        ParameterAccess.TrySet(cube.Scripts[0], "Key", 3);
        string text = Write(With(cube, Cube("Other")));

        // The editor opens the scene before the scripts are compiled
        var scene = Read(text);
        Assert.IsType<MissingScript>(scene.Roots[0].Scripts[0]);
        Assert.Equal(text, Write(scene));

        Assert.Equal(1, Reattach(scene, "public class Door : Script { public float Velocity = 1f; public int Key = 0; }"));
        var door = scene.Roots[0].Scripts[0];
        Assert.Equal(2, scene.Roots.Count);
        Assert.Equal(3, ParameterAccess.Get(door, "Key"));
        Assert.Equal(1f, ParameterAccess.Get(door, "Velocity"));
        Assert.Contains("\"Speed\": 5", Write(scene));

        // Told what the field was called, the script gets the value back
        Reattach(scene, "public class Door : Script { [FormerName(\"Speed\")] public float Velocity = 1f; public int Key = 0; }");
        door = scene.Roots[0].Scripts[0];
        Assert.Equal(5f, ParameterAccess.Get(door, "Velocity"));
        Assert.Null(door.UnknownValues);
        Assert.Contains("\"Velocity\": 5", Write(scene));
    }

    [Fact]
    public void RenamingAFieldWhileTheEditorIsOpenKeepsItsValue()
    {
        var cube = Cube();
        cube.AddScript(Compile("public class Door : Script { public float Speed = 1f; }"));
        ParameterAccess.TrySet(cube.Scripts[0], "Speed", 5f);
        var scene = With(cube);

        Reattach(scene, "public class Door : Script { public float Velocity = 1f; }");
        Assert.Contains("\"Speed\": 5", Write(scene));
        ParameterAccess.TrySet(cube.Scripts[0], "Velocity", 8f);
        Reattach(scene, "public class Door : Script { [FormerName(\"Speed\")] public float Velocity = 1f; }");
        Assert.Equal(8f, ParameterAccess.Get(cube.Scripts[0], "Velocity"));   // changed since: that wins
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void AMissingScriptIsKeptWithItsSettingsAndItsPlace()
    {
        var cube = Cube();
        cube.AddScript(Compile("public class Door : Script { public float Speed = 1f; public string Sign = \"\"; }"));
        ParameterAccess.TrySet(cube.Scripts[0], "Sign", "Entrée \"A\"");
        cube.AddScript(new Rigidbody());
        string text = Write(With(cube));

        var scene = Read(text);
        Assert.Equal(text, Write(scene));
        Assert.Equal(WithoutGuids(text), WithoutGuids(Write(With(CloneNamed(scene.Roots[0])))));   // a copy keeps it too

        Reattach(scene, "public class Door : Script { public float Speed = 1f; public string Sign = \"\"; }");
        Assert.Equal(new[] { "Door", "Rigidbody" }, scene.Roots[0].Scripts.Select(s => s.GetType().Name));
        Assert.Equal("Entrée \"A\"", ParameterAccess.Get(scene.Roots[0].Scripts[0], "Sign"));
        Assert.Equal(text, Write(scene));

        static GameObject CloneNamed(GameObject source)
        {
            var clone = source.Clone();
            clone.Name = source.Name;
            return clone;
        }
    }

    [Fact]
    public void SoundSettingsVariationsAndZonesComeBack()
    {
        var box = Cube("Cave");
        var zone = SoundZone.Make(box);
        zone.Place = SoundEnvironment.Cave;
        zone.Amount = 0.7f;
        var scene = With(box);
        var steps = new Sound("Assets/Sounds/step.wav")
        {
            Bus = SoundBus.Ambience, Priority = 3, PitchVariation = 0.1f, VolumeVariation = 0.2f,
            Spatial = true, Falloff = SoundFalloff.Smooth, Doppler = 1f, Occlusion = true,
        };
        steps.Variations.Add("Assets/Sounds/step2.wav");
        scene.Add(steps);

        var copy = Read(Write(scene));

        var sound = Assert.Single(copy.Sounds);
        Assert.Equal((SoundBus.Ambience, 3, 0.1f, 0.2f), (sound.Bus, sound.Priority, sound.PitchVariation, sound.VolumeVariation));
        Assert.Equal((SoundFalloff.Smooth, 1f, true), (sound.Falloff, sound.Doppler, sound.Occlusion));
        Assert.Equal(new[] { "Assets/Sounds/step2.wav" }, sound.Variations);
        var back = copy.Find("Cave")!;
        Assert.False(back.Visible);
        Assert.Equal((SoundEnvironment.Cave, 0.7f), (back.GetScript<SoundZone>()!.Place, back.GetScript<SoundZone>()!.Amount));
    }

    [Fact]
    public void AMissingModelIsKept()
    {
        const string text = """{ "format": 1, "objects": [ { "name": "Tree", "mesh": { "model": "Assets/Models/tree.glb" } } ] }""";
        var scene = Read(text);
        Assert.Equal("Tree", Assert.Single(scene.Roots).Name);
        Assert.Contains("\"model\": \"Assets/Models/tree.glb\"", Write(scene));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{ }")]
    [InlineData("{ \"format\": 999 }")]
    [InlineData("{ \"format\": 1, \"objects\": [ { \"name\": \"no mesh\" } ] }")]
    [InlineData("{ \"format\": 1, \"objects\": [ { \"mesh\": { \"primitive\": \"Primitives.Cube(1f)\" }, \"position\": [1, 2] } ] }")]
    [InlineData("{ \"format\": 1, \"sounds\": [ { \"name\": \"s\", \"follow\": 4 } ] }")]
    [Trait(Critical.Category, Critical.Value)]
    public void ADamagedSceneIsRefusedNotHalfLoaded(string text) => Assert.Throws<SceneFileException>(() => Read(text));

    [Fact]
    public void ATexturedTerrainComesBackWithItsLayers()
    {
        var scene = new Scene { Simulate = false };
        var terrain = new Terrain(20f, 20f, 16);
        terrain.SetLayer(1, terrain.Layers[1] with { TileSize = 9f });
        terrain.PaintTexture(Vector3.Zero, 5f, 1, 10f, 1f);
        scene.Add(terrain);

        var loaded = Read(Write(scene)).Terrains.Single();

        Assert.Equal(terrain.Layers, loaded.Layers);
        Assert.Equal(1, loaded.GetLayerAt(0f, 0f));
    }

    [Fact]
    public void ALostTerrainFileIsNotSilentlyFlat()
    {
        var scene = new Scene { Simulate = false };
        scene.Add(new Terrain(20f, 20f, 16));
        string text = Write(scene);
        Directory.Delete(Path.Combine(ModelCache.ProjectGameAssets!, "Terrains"), recursive: true);
        Assert.ThrowsAny<IOException>(() => Read(text));
    }

    [Fact]
    public void TheGameUiComesBack()
    {
        using var ui = new UiCanvas { Scale = 1.5f };
        var panel = ui.Add(new Frame { Name = "Menu", Size = new Vector2(300f, 200f) });
        panel.AddProp(new CornerProp(12f));
        panel.AddProp(new GradientProp(Color4.Red, Color4.Blue, 45f));
        panel.Add(new TextButton { Name = "Go", Text = "Jouer !", Action = "scene:Main" });

        string Json(UiCanvas canvas) => SceneWriter.ToText(SceneWriter.WriteUi(new ExportContext(new Scene(), _paths, canvas,
            new AssetShipper(Path.Combine(_root, "out"), _paths, _warnings), _warnings)));
        string text = Json(ui);
        using var copy = new UiCanvas();
        SceneFile.BuildUi(copy, (JsonObject)JsonNode.Parse(text)!);

        Assert.Equal(text, Json(copy));
        Assert.Equal("Jouer !", copy.Find<TextButton>("Go")!.Text);
        Assert.Equal(12f, copy.Find("Menu")!.GetProp<CornerProp>()!.Radius);
    }

    [Fact]
    [Trait(Critical.Category, Critical.Value)]
    public void SaveWritesOneFilePerSceneAndKeepsThePreviousOnes()
    {
        var main = With(Cube());
        main.Name = "Main";
        var second = With(Cube("Two"));
        second.Name = "Niveau 2";
        using var ui = new UiCanvas();
        // A game from before the scene files, in a project from before
        Directory.Delete(_paths.Scenes, recursive: true);
        Directory.CreateDirectory(_paths.GeneratedGame);
        File.WriteAllText(_paths.GeneratedGameFile, "// old levels");

        new GameExporter(new[] { main, second }, _paths, ui).Generate();
        string scenes = Path.GetDirectoryName(_paths.SceneList)!;
        Assert.Equal(new[] { "Main.scene", "Niveau2.scene", "game.json" }, Directory.GetFiles(scenes).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        var list = SceneFile.Read(_paths.SceneList)["scenes"]!.AsArray();
        Assert.Equal(new[] { "Main", "Niveau 2" }, list.Select(s => (string)s!["name"]!));
        Assert.DoesNotContain("Cube", File.ReadAllText(_paths.GeneratedGameFile));   // no level in the code

        string backups = Path.Combine(_paths.Root, SceneBackups.FolderName);
        string old = Assert.Single(Directory.GetDirectories(backups));
        Assert.Equal("// old levels", File.ReadAllText(Path.Combine(old, "Game.cs.bak")));
    }

    [Fact]
    public void OnlyTheLatestBackupsThatDifferAreKept()
    {
        string root = Path.Combine(_paths.Root, SceneBackups.FolderName);
        for (int i = 0; i < SceneBackups.Kept; i++) Directory.CreateDirectory(Path.Combine(root, $"2020-01-01 00-00-{i:00}"));
        Directory.CreateDirectory(Path.Combine(root, "mine"));
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.SceneList)!);
        File.WriteAllText(_paths.SceneList, "{}");

        Assert.NotNull(SceneBackups.Make(_paths));
        Assert.Null(SceneBackups.Make(_paths));   // nothing changed since
        Assert.False(Directory.Exists(Path.Combine(root, "2020-01-01 00-00-00")));
        Assert.Equal(SceneBackups.Kept + 1, Directory.GetDirectories(root).Length);
        Assert.True(Directory.Exists(Path.Combine(root, "mine")));
    }
}
