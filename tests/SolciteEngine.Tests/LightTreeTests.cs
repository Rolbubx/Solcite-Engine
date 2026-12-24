using OpenTK.Mathematics;
using SolciteEngine.Core;
using Xunit;

namespace SolciteEngine.Tests;

/// <summary>The tree the lit shader walks must give every point the lights that reach it, whatever their number.</summary>
public class LightTreeTests
{
    private static readonly Dictionary<Light, LightTree.LightShadow> NoShadows = new();

    private static (List<PointLight> points, List<SpotLight> spots) Lights(int count)
    {
        var random = new Random(3);
        Vector3 Next(float size) => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * size;
        var points = new List<PointLight>();
        var spots = new List<SpotLight>();
        for (int i = 0; i < count; i++)
        {
            if (i % 3 == 0) spots.Add(new SpotLight(Next(100f), Next(1f)) { Range = 2f + random.NextSingle() * 20f, OuterAngle = 5f + random.NextSingle() * 84f });
            else points.Add(new PointLight(Next(100f), range: 1f + random.NextSingle() * 15f));
        }
        return (points, spots);
    }

    /// <summary>Walks the tree as lit.frag does; returns the positions of the lights that reach <paramref name="p"/>.</summary>
    private static List<Vector3> Walk(ReadOnlySpan<Vector4> texels, Vector3 p, out int steps)
    {
        var found = new List<Vector3>();
        steps = 0;
        for (int i = 0; i < texels.Length; steps++)
        {
            Vector4 a = texels[i], b = texels[i + 1];
            if (b.W < 0f)
            {
                bool inside = p.X >= a.X && p.Y >= a.Y && p.Z >= a.Z && p.X <= b.X && p.Y <= b.Y && p.Z <= b.Z;
                i = inside ? i + 2 : (int)a.W;
                continue;
            }
            int light = i;
            i += b.W < 0.5f ? 2 : b.W < 1.5f ? 4 : 8;
            var to = a.Xyz - p;
            if (to.Length >= a.W) continue;
            if (b.W > 0.5f && Vector3.Dot(to.Normalized(), -texels[light + 2].Xyz) <= texels[light + 2].W) continue;
            found.Add(a.Xyz);
        }
        return found;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(9)]
    [InlineData(3000)]
    public void FindsExactlyTheLightsThatReachAPoint(int count)
    {
        var (points, spots) = Lights(count);
        var tree = new LightTree();
        tree.Build(points, spots, NoShadows, Vector3.Zero, int.MaxValue);
        Assert.Equal(count, tree.Count);

        var random = new Random(4);
        long steps = 0;
        int reached = 0;
        for (int i = 0; i < 500; i++)
        {
            var p = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 110f;
            var expected = points.Where(l => (l.Position - p).Length < l.Range).Select(l => l.Position)
                .Concat(spots.Where(s => (s.Position - p).Length < s.Range &&
                    Vector3.Dot((s.Position - p).Normalized(), -s.Direction) > MathF.Cos(MathHelper.DegreesToRadians(s.OuterAngle))).Select(s => s.Position)).ToList();
            var found = Walk(tree.Texels, p, out int taken);
            Assert.Equal(expected.Count, found.Count);
            Assert.True(expected.ToHashSet().SetEquals(found));
            steps += taken;
            reached += found.Count;
        }
        if (count == 3000) Assert.True(steps / 500 < 600, $"{steps / 500} steps per point for {count} lights");
    }

    [Fact]
    public void KeepsTheClosestLightsWhenThereIsNoRoom()
    {
        var points = Enumerable.Range(0, 100).Select(i => new PointLight(new Vector3(i * 10f, 0f, 0f), range: 5f)).Reverse().ToList();
        var tree = new LightTree();
        tree.Build(points, Array.Empty<SpotLight>(), NoShadows, Vector3.Zero, maxTexels: 40);
        Assert.InRange(tree.Texels.Length, 30, 40);
        for (int i = 0; i < tree.Count; i++) Assert.Single(Walk(tree.Texels, new Vector3(i * 10f, 1f, 0f), out _));
        Assert.Empty(Walk(tree.Texels, new Vector3(990f, 1f, 0f), out _));
    }

    [Fact]
    public void LeavesOutLightsThatCannotShine()
    {
        var tree = new LightTree();
        tree.Build(new[]
        {
            new PointLight(Vector3.Zero) { Enabled = false }, new PointLight(Vector3.Zero, range: 0f),
            new PointLight(new Vector3(float.NaN, 0f, 0f)), new PointLight(Vector3.One),
        }, Array.Empty<SpotLight>(), NoShadows, Vector3.Zero, int.MaxValue);
        Assert.Equal(1, tree.Count);
        tree.Build(Array.Empty<PointLight>(), Array.Empty<SpotLight>(), NoShadows, Vector3.Zero, int.MaxValue);
        Assert.Equal(0, tree.Texels.Length);
    }

    [Fact]
    public void ASpotWithAShadowCarriesItsMatrix()
    {
        var spot = new SpotLight(new Vector3(0f, 5f, 0f), -Vector3.UnitY);
        var matrix = SmlsAtlas.SpotMatrix(spot, out float tanHalf);
        var tree = new LightTree();
        tree.Build(Array.Empty<PointLight>(), new[] { spot },
            new Dictionary<Light, LightTree.LightShadow> { [spot] = new(0.25f, new Vector2(0.25f, 0.5f), tanHalf, matrix) }, Vector3.Zero, int.MaxValue);
        Assert.Equal(8, tree.Texels.Length);
        Assert.Equal(2.25f, tree.Texels[1].W);   // 2 + the side of its tile
        Assert.Equal(new Vector3(0.25f, 0.5f, tanHalf), tree.Texels[3].Yzw);
        Assert.Equal(matrix, new Matrix4(tree.Texels[4], tree.Texels[5], tree.Texels[6], tree.Texels[7]));
    }
}
