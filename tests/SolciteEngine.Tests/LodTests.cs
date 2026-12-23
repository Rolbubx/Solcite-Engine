using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Levels of detail: what meshoptimizer makes of a mesh, and which level gets picked.</summary>
public class LodTests
{
    public LodTests() => Mesh.Headless = true;

    [Fact]
    public void EachLevelIsSmallerAndUsesTheMeshVertices()
    {
        var mesh = Primitives.Sphere(0.5f, 64);
        mesh.GenerateLods();

        Assert.NotEmpty(mesh.Lods);
        int previous = mesh.Indices.Length;
        float error = 0f;
        foreach (var lod in mesh.Lods)
        {
            Assert.True(lod.Indices.Length <= previous * 4 / 5);
            Assert.True(lod.Error >= error);
            Assert.All(lod.Indices, i => Assert.True(i < mesh.Vertices.Length));
            previous = lod.Indices.Length;
            error = lod.Error;
        }
    }

    [Fact]
    public void TheMoreErrorAllowedTheCoarserTheLevel()
    {
        var mesh = Primitives.Sphere(0.5f, 64);
        mesh.GenerateLods();

        Assert.Equal(0, mesh.LodFor(0f));
        Assert.Equal(mesh.Lods.Count, mesh.LodFor(100f));
        Assert.Equal(1, mesh.LodFor(mesh.Lods[0].Error));
    }

    [Fact]
    public void SmallMeshesStayAsTheyAre()
    {
        var cube = Primitives.Cube(1f);
        cube.GenerateLods();
        Assert.Empty(cube.Lods);
    }

    [Fact]
    public void EditingTheMeshDropsItsLevels()
    {
        var mesh = Primitives.Sphere(0.5f, 64);
        mesh.GenerateLods();
        mesh.UpdateVertices();
        Assert.Empty(mesh.Lods);
    }

    /// <summary>Square leaves scattered in a ball, each its own piece.</summary>
    private static Mesh Leaves(int count, bool parallel = false)
    {
        var random = new Random(1);
        float Next() => (float)random.NextDouble() * 2f - 1f;
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        for (int i = 0; i < count; i++)
        {
            var center = new Vector3(Next(), Next(), Next()) * 2f;
            var normal = parallel ? Vector3.UnitY : Vector3.Normalize(new Vector3(Next(), Next(), Next()));
            var a = Vector3.Normalize(Vector3.Cross(normal, new Vector3(0.3f, 0.5f, 0.8f))) * 0.05f;
            var b = Vector3.Cross(normal, a);
            uint s = (uint)vertices.Count;
            foreach (var corner in new[] { -a - b, a - b, a + b, b - a })
                vertices.Add(new Vertex(center + corner, normal, Vector2.Zero));
            indices.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }
        return new Mesh(vertices.ToArray(), indices.ToArray());
    }

    private static float Area(Mesh mesh, MeshLod lod)
    {
        var all = mesh.Vertices.Concat(lod.ExtraVertices).ToArray();
        float area = 0f;
        for (int i = 0; i < lod.Indices.Length; i += 3)
        {
            var a = all[lod.Indices[i]].Position;
            area += Vector3.Cross(all[lod.Indices[i + 1]].Position - a, all[lod.Indices[i + 2]].Position - a).Length * 0.5f;
        }
        return area;
    }

    [Fact]
    public void FoliageKeepsFewerLargerLeavesOfTheSameArea()
    {
        var mesh = Leaves(1024);
        mesh.GenerateLods(lockBorder: true);   // as for a tree whose trunk is another part

        Assert.Equal(5, mesh.Lods.Count);
        float full = 1024 * 0.01f;
        for (int level = 0; level < mesh.Lods.Count; level++)
        {
            var lod = mesh.Lods[level];
            Assert.Equal((1024 >> (level + 1)) * 6, lod.Indices.Length);
            Assert.InRange(Area(mesh, lod), full * 0.99f, full * 1.01f);
            if (level > 0) Assert.True(lod.Error > mesh.Lods[level - 1].Error);
        }
    }

    [Fact]
    public void FlatTilesAreNotTakenForLeaves()
    {
        var mesh = Leaves(1024, parallel: true);
        mesh.GenerateLods(lockBorder: true);
        Assert.Empty(mesh.Lods);
    }

    [Fact]
    public void DifferentLevelsAreDifferentBatches()
    {
        var sphere = Primitives.Sphere(0.5f, 64);
        sphere.GenerateLods();
        var model = Model.FromMesh(sphere);
        var near = new GameObject(model);
        var far = new GameObject(model);
        far.LodError = 100f;

        using var batcher = new InstanceBatcher();
        batcher.Add(near, null);
        batcher.Add(far, null);
        Assert.Equal(2, batcher.Pending.Count);
    }
}
