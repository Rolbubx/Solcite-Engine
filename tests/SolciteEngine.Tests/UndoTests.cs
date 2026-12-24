using SolciteEngine.Core.Fluid;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor.Undo;
using SolciteEngine.Scripting;
using SolciteEngine.UI;
using Xunit;

namespace SolciteEngine.Tests;

public sealed class UndoTests
{
    static UndoTests() => Mesh.Headless = true;

    private static Type? ScriptType(string name) => typeof(Rigidbody).Assembly.GetType(name);

    private static (Scene scene, UndoHistory history, GameObject cube) Setup()
    {
        var scene = new Scene { Simulate = false };
        var cube = new GameObject(Utils.Primitives.Cube(1f), new Vector3(1f, 2f, 3f)) { Name = "Cube" };
        scene.Add(cube);
        return (scene, new UndoHistory(() => SceneCapture.Scene(scene, null, ScriptType)), cube);
    }

    [Fact]
    public void UndoesAndRedoesAChange()
    {
        var (_, history, cube) = Setup();
        cube.Position = new Vector3(5f, 0f, 0f);
        cube.Name = "Moved";
        cube.Color = Color4.Red;
        Assert.True(history.Commit());

        Assert.True(history.Undo());
        Assert.Equal(new Vector3(1f, 2f, 3f), cube.Position);
        Assert.Equal("Cube", cube.Name);
        Assert.Equal(Color4.White, cube.Color);

        Assert.True(history.Redo());
        Assert.Equal(new Vector3(5f, 0f, 0f), cube.Position);
        Assert.Equal("Moved", cube.Name);
        Assert.Equal(Color4.Red, cube.Color);
    }

    [Fact]
    public void BringsBackTheSameDeletedObjectWithItsChildrenAndScripts()
    {
        var (scene, history, cube) = Setup();
        var child = new GameObject(Utils.Primitives.Cube(1f)) { Name = "Child" };
        cube.AddChild(child);
        var body = child.AddScript<Rigidbody>();
        body.Mass = 7f;
        history.Commit();

        scene.Remove(cube);
        history.Commit();
        Assert.Empty(scene.Roots);

        history.Undo();
        Assert.Same(cube, Assert.Single(scene.Roots));
        Assert.Same(child, Assert.Single(cube.Children));
        Assert.Same(scene, child.Scene);
        Assert.Equal(7f, Assert.IsType<Rigidbody>(Assert.Single(child.Scripts)).Mass);
        Assert.False(cube.IsDestroyed);
    }

    [Fact]
    public void UndoesAddingParentingScriptsAndLights()
    {
        var (scene, history, cube) = Setup();
        var other = new GameObject(Utils.Primitives.Cube(1f)) { Name = "Other" };
        scene.Add(other);
        history.Commit();

        cube.AddChild(other);
        history.Commit();
        cube.AddScript<Rigidbody>();
        history.Commit();
        scene.AddLight(new PointLight(Vector3.One) { Name = "Lamp" });
        history.Commit();

        history.Undo();
        Assert.Empty(scene.PointLights);
        history.Undo();
        Assert.Empty(cube.Scripts);
        history.Undo();
        Assert.Null(other.Parent);
        Assert.Equal(2, scene.Roots.Count);
        history.Undo();
        Assert.Same(cube, Assert.Single(scene.Roots));

        while (history.Redo()) { }
        Assert.Same(cube, other.Parent);
        Assert.Single(cube.Scripts);
        Assert.Equal("Lamp", Assert.Single(scene.PointLights).Name);
    }

    [Fact]
    public void UndoesTerrainSculptingAndReplacement()
    {
        var (scene, history, _) = Setup();
        var terrain = new Terrain(20f, 20f, 16);
        scene.Add(terrain);
        history.Commit();
        string flat = terrain.ExportHeights();

        terrain.Sculpt(TerrainBrush.Raise, Vector3.Zero, 5f, 10f, 1f);
        terrain.Apply();
        history.Commit();
        history.Undo();
        Assert.Equal(flat, terrain.ExportHeights());

        scene.Remove(terrain);
        history.Commit();
        history.Undo();
        Assert.Same(terrain, Assert.Single(scene.Terrains));
        Assert.Contains(terrain.Object, scene.Roots);
    }

    [Fact]
    public void ANewChangeForgetsRedoAndAnUnchangedSceneMakesNoStep()
    {
        var (scene, history, cube) = Setup();
        scene.Sun = new Sun { TimeSpeed = 1f };
        scene.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer() });
        scene.Rain = new Rain();
        var lamp = new PointLight(Vector3.One);
        scene.AddLight(lamp);
        lamp.AttachTo(cube);
        history.Clear();

        // The world keeps running while editing: the clock, the clouds and the sky's light are not edits
        for (int i = 0; i < 30; i++) scene.Update(0.1f);
        Assert.False(history.Commit());

        cube.Position = Vector3.Zero;
        history.Commit();
        history.Undo();
        Assert.True(history.CanRedo);
        cube.Position = Vector3.UnitX;
        Assert.False(history.Redo());
        Assert.Equal(Vector3.UnitX, cube.Position);
    }

    [Fact]
    public void DestroysADeletedObjectOnceNoStepCanBringItBack()
    {
        var (scene, history, cube) = Setup();
        scene.Remove(cube);
        history.Commit();
        Assert.False(cube.IsDestroyed);

        for (int i = 0; i <= UndoHistory.MaxSteps; i++)
        {
            scene.Fog = i + 1;
            history.Commit();
        }
        Assert.True(cube.IsDestroyed);
    }

    [Fact]
    public void UndoesGameUiEdits()
    {
        var canvas = new UiCanvas();
        var history = new UndoHistory(() => SceneCapture.Ui(canvas));
        var panel = canvas.Add(new UiElement(UiKind.Panel) { Name = "Panel" });
        var label = canvas.Add(new UiElement(UiKind.Label) { Name = "Score" }, panel);
        history.Commit();

        label.Text = "12";
        history.Commit();
        canvas.Remove(panel);
        history.Commit();

        history.Undo();
        Assert.Same(panel, Assert.Single(canvas.Roots));
        Assert.Same(label, Assert.Single(panel.Children));
        history.Undo();
        Assert.Equal("Label", label.Text);
    }

    [Fact]
    public void UndoesPouringResizingAndSources_ButNotWhatTheWaterDoesByItself()
    {
        var (scene, history, _) = Setup();
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f);
        scene.Add(fluid);
        history.Commit();

        fluid.AddWater(new Vector3(0f, 1f, 0f), 4f, 1f);
        Assert.True(history.Commit());
        for (int i = 0; i < 120; i++) fluid.Step();
        Assert.False(history.Commit());   // it only flowed

        fluid.SetBox(new Vector3(2f, -1f, 0f), 4f, 8f, 0.25f);
        history.Commit();
        Assert.True(fluid.TotalVolume < 3.9);
        fluid.Sources.Add(new FluidSource { Rate = 2f });
        history.Commit();
        fluid.Sources[0].Rate = 3f;
        history.Commit();

        history.Undo();
        Assert.Equal(2f, fluid.Sources[0].Rate);
        history.Undo();
        Assert.Empty(fluid.Sources);
        history.Undo();
        Assert.Equal((32, 32, Vector3.Zero), (fluid.CellsX, fluid.CellsZ, fluid.Position));
        Assert.Equal(4.0, fluid.TotalVolume, 0.01);
        history.Undo();
        Assert.Equal(0.0, fluid.TotalVolume);
        history.Redo();
        Assert.Equal(4.0, fluid.TotalVolume, 0.01);

        scene.Remove(fluid);
        history.Commit();
        history.Undo();
        Assert.Same(fluid, Assert.Single(scene.Fluids));
        Assert.Equal(4.0, fluid.TotalVolume, 0.01);
    }
}
