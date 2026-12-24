// Proprietary (SMLS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>SMLS without the GPU: the tiles of the atlas, their sizes, and when a shadow map is drawn again.</summary>
public class SmlsTests
{
    public SmlsTests() => Mesh.Headless = true;

    [Fact]
    public void TilesNeverOverlapAndFreedSpaceMergesBack()
    {
        var random = new Random(1);
        var atlas = new SmlsAllocator(2048);
        var taken = new List<SmlsTile>();
        for (int i = 0; i < 2000; i++)
        {
            if (taken.Count > 0 && random.Next(3) == 0)
            {
                int at = random.Next(taken.Count);
                atlas.Free(taken[at]);
                taken.RemoveAt(at);
                continue;
            }
            if (!atlas.TryAllocate(128 << random.Next(4), out var tile)) continue;
            Assert.True(tile.X >= 0 && tile.Y >= 0 && tile.X + tile.Size <= 2048 && tile.Y + tile.Size <= 2048);
            Assert.DoesNotContain(taken, other => tile.X < other.X + other.Size && other.X < tile.X + tile.Size &&
                                                  tile.Y < other.Y + other.Size && other.Y < tile.Y + tile.Size);
            taken.Add(tile);
        }
        foreach (var tile in taken) atlas.Free(tile);
        Assert.True(atlas.TryAllocate(2048, out _));
    }

    [Fact]
    public void TheSizeOnlyChangesWellPastTheHalfwayPoint()
    {
        Assert.Equal(128, SmlsAtlas.TileSize(3f, 0, 1024));
        Assert.Equal(1024, SmlsAtlas.TileSize(5000f, 0, 1024));
        Assert.Equal(256, SmlsAtlas.TileSize(370f, 256, 1024));   // nearer 512, but not by enough
        Assert.Equal(512, SmlsAtlas.TileSize(370f, 0, 1024));
        Assert.Equal(512, SmlsAtlas.TileSize(420f, 256, 1024));
    }

    [Fact]
    public void WhenTheAtlasIsFullTheLeastImportantLightsGiveWayFirst()
    {
        var sizes = new[] { 1024, 1024, 1024, 1024, 1024 };
        SmlsAtlas.Fit(sizes, new[] { 1, 1, 1, 1, 1 }, 2048L * 2048);
        Assert.Equal(new[] { 1024, 1024, 1024, 512, 512 }, sizes);

        sizes = new int[20];
        Array.Fill(sizes, 128);
        SmlsAtlas.Fit(sizes, Enumerable.Repeat(1, 20).ToArray(), 16L * 128 * 128);
        Assert.Equal(16, sizes.Count(s => s == 128));
        Assert.All(sizes[16..], s => Assert.Equal(0, s));
    }

    private static Scene Spots(int count)
    {
        var scene = new Scene();
        for (int i = 0; i < count; i++)
            scene.AddLight(new SpotLight(new Vector3(i * 3f, 3f, 0f), -Vector3.UnitY) { Range = 6f, CastShadow = true });
        return scene;
    }

    [Fact]
    public void ManyMoreThanSixteenLightsGetShadowsSizedByDistance()
    {
        var scene = Spots(100);
        var cache = new SmlsCache();
        cache.Plan(scene, new Vector3(0f, 2f, 4f), 900f);

        Assert.Equal(100, cache.Entries.Count);
        Assert.Equal(SmlsAtlas.FullSize, cache.AtlasSize);
        Assert.Same(scene.SpotLights[0], cache.Entries[0].Light);
        Assert.True(cache.Entries[0].Size > cache.Entries[^1].Size);
    }

    [Fact]
    public void LightsKeepTheirTilesFromOneFrameToTheNext()
    {
        var scene = Spots(20);
        scene.AddLight(new PointLight(new Vector3(0f, 2f, 0f)) { CastShadow = true });
        scene.AddLight(new PointLight(new Vector3(5f, 2f, 0f)));   // casts none
        var cache = new SmlsCache();
        cache.Plan(scene, Vector3.Zero, 900f);
        var before = cache.Entries.ToDictionary(e => e.Light, e => e.Tiles);
        cache.Plan(scene, new Vector3(0.05f, 0f, 0f), 900f);

        Assert.Equal(21, cache.Entries.Count);
        Assert.Equal(6, before[scene.PointLights[0]].Length);
        Assert.All(cache.Entries, e => Assert.Same(before[e.Light], e.Tiles));
    }

    private static ulong Signature(SpotLight spot, List<GameObject> objects)
    {
        var casters = new List<SmlsCache.Caster>();
        SmlsCache.Collect(objects, casters);
        return SmlsCache.Signature(SmlsAtlas.SpotMatrix(spot, out _), new SmlsTile(0, 0, 512), casters, new List<GameObject>());
    }

    [Fact]
    public void AMapIsDrawnAgainOnlyWhenWhatItShowsChanges()
    {
        var spot = new SpotLight(new Vector3(0f, 5f, 0f), -Vector3.UnitY) { Range = 8f };
        var inside = new GameObject(Primitives.Cube(1f), 0f, 0.5f, 0f);
        var outside = new GameObject(Primitives.Cube(1f), 40f, 0.5f, 0f);
        var objects = new List<GameObject> { inside, outside };
        ulong first = Signature(spot, objects);

        Assert.Equal(first, Signature(spot, objects));
        outside.Translate(1f, 0f, 0f);
        Assert.Equal(first, Signature(spot, objects));
        objects.Reverse();
        Assert.Equal(first, Signature(spot, objects));

        inside.RotateY(10f);
        ulong turned = Signature(spot, objects);
        Assert.NotEqual(first, turned);
        inside.Visible = false;
        Assert.NotEqual(turned, Signature(spot, objects));
        inside.Visible = true;
        spot.Position += new Vector3(0.1f, 0f, 0f);
        Assert.NotEqual(turned, Signature(spot, objects));
    }

    [Theory]
    [InlineData(1f, 0.2f, 0.3f, 0)]
    [InlineData(-1f, 0.2f, 0.3f, 1)]
    [InlineData(0.2f, 1f, 0.3f, 2)]
    [InlineData(0.2f, -1f, 0.3f, 3)]
    [InlineData(0.2f, 0.3f, 1f, 4)]
    [InlineData(0.2f, 0.3f, -1f, 5)]
    public void APointLightFaceLooksWhereTheShaderReads(float x, float y, float z, int face)
    {
        var light = new PointLight(new Vector3(1f, 2f, 3f)) { Range = 10f };
        var direction = new Vector3(x, y, z);
        var matrix = SmlsAtlas.PointMatrix(light, face, 256);
        var clip = Vector4.TransformRow(new Vector4(light.Position + direction * 2f, 1f), matrix);

        // As pointShadow in smls_shadow.glsl
        var axis = Vector3.Zero;
        axis[face / 2] = face % 2 == 0 ? 1f : -1f;
        var right = Vector3.Cross(axis, face / 2 == 1 ? Vector3.UnitZ : Vector3.UnitY);
        var up = Vector3.Cross(right, axis);
        var offset = direction * 2f;
        float along = Vector3.Dot(offset, axis), tanHalf = 256f / 252f;

        Assert.Equal(along, clip.W, 3);
        Assert.Equal(Vector3.Dot(offset, right) / (along * tanHalf), clip.X / clip.W, 3);
        Assert.Equal(Vector3.Dot(offset, up) / (along * tanHalf), clip.Y / clip.W, 3);
    }

    [Fact]
    public void APointLightWithShadowsTakesItsSixCornersIntoTheTree()
    {
        var light = new PointLight(new Vector3(0f, 1f, 0f));
        var corners = Enumerable.Range(0, 6).Select(i => new Vector2(i / 8f, 0.5f)).ToArray();
        var tree = new LightTree();
        tree.Build(new[] { light }, Array.Empty<SpotLight>(),
            new Dictionary<Light, LightTree.LightShadow> { [light] = new(0.125f, default, 0f, default, corners) }, Vector3.Zero, int.MaxValue);

        Assert.Equal(5, tree.Texels.Length);
        Assert.Equal(3.125f, tree.Texels[1].W);
        Assert.Equal(new Vector4(4f / 8f, 0.5f, 5f / 8f, 0.5f), tree.Texels[4]);
    }
}
