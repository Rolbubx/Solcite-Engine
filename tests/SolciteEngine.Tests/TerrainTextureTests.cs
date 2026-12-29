using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

public class TerrainTextureTests
{
    private static Terrain Make()
    {
        Mesh.Headless = true;
        return new Terrain(32f, 32f, 32);
    }

    private static string Data(Terrain terrain)
    {
        string file = Path.Combine(Path.GetTempPath(), $"solcite-terrain-{Guid.NewGuid():N}.terrain");
        terrain.SaveData(file);
        return file;
    }

    [Fact]
    public void PaintingATextureShowsItsLayer()
    {
        var terrain = Make();
        Assert.False(terrain.HasTextures);
        Assert.Equal(-1, terrain.GetLayerAt(0f, 0f));

        terrain.PaintTexture(Vector3.Zero, 6f, 2, 10f, 1f);

        Assert.True(terrain.HasTextures);
        Assert.Equal(2, terrain.GetLayerAt(0f, 0f));
        Assert.Equal(-1, terrain.GetLayerAt(14f, 14f));
    }

    [Fact]
    public void PaintingAnotherTextureOrAColourReplacesIt()
    {
        var terrain = Make();
        terrain.PaintTexture(Vector3.Zero, 6f, 2, 10f, 1f);
        terrain.PaintTexture(Vector3.Zero, 6f, 3, 10f, 1f);
        Assert.Equal(3, terrain.GetLayerAt(0f, 0f));
        Assert.Equal(0f, terrain.GetWeight(16, 16, 2), 3);

        terrain.Paint(Vector3.Zero, 20f, Color4.Red, 10f, 1f);
        Assert.Equal(-1, terrain.GetLayerAt(0f, 0f));
    }

    [Fact]
    public void WeightsAreSavedAndLoaded()
    {
        var terrain = Make();
        terrain.PaintTexture(new Vector3(4f, 0f, -4f), 6f, 1, 10f, 1f);
        var loaded = Make();
        string file = Data(terrain);
        try { loaded.LoadData(file); }
        finally { File.Delete(file); }

        Assert.Equal(1, loaded.GetLayerAt(4f, -4f));
        Assert.Equal(terrain.ExportColors(), loaded.ExportColors());
    }

    [Fact]
    public void AnUntexturedTerrainIsSavedAsBefore()
    {
        var terrain = Make();
        string file = Data(terrain);
        try
        {
            Assert.Equal(16 + 33 * 33 * 8, new FileInfo(file).Length);   // header, heights, colours
            var painted = Make();
            painted.PaintTexture(Vector3.Zero, 6f, 1, 10f, 1f);
            painted.LoadData(file);
            Assert.False(painted.HasTextures);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void RemovingALayerKeepsTheOthers()
    {
        var terrain = Make();
        int added = terrain.AddLayer(new TerrainLayer("Extra", "builtin:sand"));
        terrain.PaintTexture(Vector3.Zero, 6f, added, 10f, 1f);
        terrain.RemoveLayer(1);
        Assert.Equal(added - 1, terrain.GetLayerAt(0f, 0f));
    }
}
