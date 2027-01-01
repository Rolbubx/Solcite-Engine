using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor.Undo;
using Xunit;

namespace SolciteEngine.Tests;

/// <summary>The ambient light: set by the physical sky, or by the user.</summary>
public sealed class AmbientTests
{
    private static Scene Lit()
    {
        var scene = new Scene { Simulate = false, Sun = new Sun { TimeOfDay = 14f }, Skybox = new Skybox(new PhysicalSky()) };
        scene.Update(0.1f);
        return scene;
    }

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True((expected - actual).Length < 1e-3f, $"{expected} / {actual}");

    [Fact]
    public void ChosenAmbientStaysAndLightsObjects()
    {
        var scene = Lit();
        var fromSky = (Vector3[])scene.SkyHarmonics!.Clone();
        var (color, intensity) = (scene.AmbientColor, scene.AmbientIntensity);

        // Taking over changes nothing until a value does
        scene.Skybox!.Physical!.AutoAmbient = false;
        scene.Update(0.1f);
        for (int i = 0; i < 9; i++) Near(fromSky[i], scene.SkyHarmonics![i]);

        scene.AmbientIntensity = intensity * 2f;
        scene.Update(0.1f);
        for (int i = 0; i < 9; i++) Near(fromSky[i] * 2f, scene.SkyHarmonics![i]);

        scene.AmbientColor = Color4.Red;
        scene.Update(0.1f);
        Assert.Equal(Color4.Red, scene.AmbientColor);
        Assert.True(scene.SkyHarmonics![0].X > 0f);
        Near(Vector3.Zero, new Vector3(0f, scene.SkyHarmonics[0].Y, scene.SkyHarmonics[0].Z));

        scene.Skybox.Physical.AutoAmbient = true;
        scene.Update(0.1f);
        Assert.Equal(color, scene.AmbientColor);
        Assert.Equal(intensity, scene.AmbientIntensity);
        Near(fromSky[0], scene.SkyHarmonics![0]);
    }

    [Fact]
    public void ASkyThatIsOffNoLongerLightsObjects()
    {
        var scene = Lit();
        scene.Skybox!.Physical!.Enabled = false;
        scene.AmbientColor = Color4.Red;
        scene.Update(0.1f);
        Assert.Null(scene.SkyHarmonics);
        Assert.Equal(Color4.Red, scene.AmbientColor);
    }

    [Fact]
    public void AnAmbientEditCanBeUndoneAndRedone()
    {
        var scene = Lit();
        var color = scene.AmbientColor;
        var history = new UndoHistory(() => SceneCapture.Scene(scene, null, _ => null));
        scene.Skybox!.Physical!.AutoAmbient = false;
        scene.AmbientColor = Color4.Red;
        Assert.True(history.Commit());

        Assert.True(history.Undo());
        scene.Update(0.1f);
        Assert.Equal(color, scene.AmbientColor);

        Assert.True(history.Redo());
        scene.Update(0.1f);
        Assert.Equal(Color4.Red, scene.AmbientColor);
    }
}
