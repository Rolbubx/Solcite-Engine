using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor.Undo;

namespace SolciteEngine.Tests;

/// <summary>Grass keeps its own wind unless told to follow the scene's.</summary>
public sealed class GrassWindTests
{
    [Fact]
    public void GrassLoadedWithoutUseSceneWind_UsesItsOwn()
    {
        // What the generated code of a scene without the setting does
        Assert.False(new GrassLayer { Height = 0.6f }.UseSceneWind);
    }

    [Theory]
    [InlineData("WindStrength")]
    [InlineData("WindSpeed")]
    [InlineData("WindDirection")]
    public void SettingAWindValue_UsesTheGrassWind(string setting)
    {
        var grass = new GrassLayer { UseSceneWind = true };
        if (setting == "WindStrength") grass.WindStrength = 0.8f;
        else if (setting == "WindSpeed") grass.WindSpeed = 3f;
        else grass.WindDirection = new Vector2(0f, 1f);

        Assert.False(grass.UseSceneWind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Undo_RestoresTheValuesAndWhichWindIsUsed(bool follows)
    {
        var grass = new GrassLayer { WindStrength = 0.5f };
        grass.UseSceneWind = follows;
        var scene = new Scene { Simulate = false, Grass = grass };
        var history = new UndoHistory(() => SceneCapture.Scene(scene, null, _ => null));

        grass.WindStrength = 1.2f;
        grass.UseSceneWind = follows;
        Assert.True(history.Commit());

        Assert.True(history.Undo());
        Assert.Equal(0.5f, grass.WindStrength);
        Assert.Equal(follows, grass.UseSceneWind);
        Assert.True(history.Redo());
        Assert.Equal(1.2f, grass.WindStrength);
        Assert.Equal(follows, grass.UseSceneWind);
    }
}
