using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

/// <summary>Dynamic foliage: a model with bones sways in the scene's wind. No window needed.</summary>
public sealed class FoliageTests
{
    static FoliageTests() => Mesh.Headless = true;

    /// <summary>A trunk of three bones, one metre apart, and a level branch of two bones leaving its second one.</summary>
    private static Model Tree()
    {
        var skeleton = new Skeleton(
            new[] { "root", "trunk1", "trunk2", "branch", "branchTip" },
            new[] { -1, 0, 1, 1, 3 },
            new[]
            {
                Matrix4.Identity,
                Matrix4.CreateTranslation(0f, 1f, 0f),
                Matrix4.CreateTranslation(0f, 1f, 0f),
                Matrix4.CreateTranslation(0f, 0f, 1f),
                Matrix4.CreateTranslation(0f, 0f, 1f),
            });
        var vertices = new[] { new Vertex(), new Vertex(), new Vertex() };
        var mesh = new Mesh(vertices, new uint[] { 0, 1, 2 });
        var weights = new VertexSkin[3];
        Array.Fill(weights, new VertexSkin { Weights = new Vector4(1f, 0f, 0f, 0f) });
        var nodes = new[] { 0, 1, 2, 3, 4 };
        mesh.SetSkin(new MeshSkin(weights, nodes, nodes.Select(_ => Matrix4.Identity).ToArray()));
        var model = Model.FromMesh(mesh);
        model.Skeleton = skeleton;
        return model;
    }

    private static (Scene, GameObject) Planted(float strength)
    {
        var scene = new Scene { Simulate = false };
        scene.Wind.Strength = strength;
        scene.Wind.Direction = new Vector2(1f, 0f);
        var tree = new GameObject(Tree(), Vector3.Zero) { Foliage = new FoliageSway() };
        scene.Add(tree);
        return (scene, tree);
    }

    private static Vector3 At(GameObject tree, int node) => tree.Pose!.NodeMatrix(node).ExtractTranslation();

    /// <summary>Many loose leaves: finding them must not use the stack up, one triangle at a time.</summary>
    [Fact]
    public void AVeryLeafyMeshDoesNotOverflowTheStack()
    {
        var random = new Random(2);
        Vector3 Somewhere() => new((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble());
        var vertices = new List<Vertex>();
        for (int leaf = 0; leaf < 120_000; leaf++)
        {
            var at = Somewhere() * 20f;
            vertices.Add(new Vertex(at, Vector3.UnitY, Vector2.Zero));
            vertices.Add(new Vertex(at + Somewhere() * 0.1f, Vector3.UnitY, Vector2.Zero));
            vertices.Add(new Vertex(at + Somewhere() * 0.1f, Vector3.UnitY, Vector2.Zero));
        }
        var mesh = new Mesh(vertices.ToArray(), Enumerable.Range(0, vertices.Count).Select(i => (uint)i).ToArray());

        MeshLod[] levels = Array.Empty<MeshLod>();
        var thread = new Thread(() => levels = MeshSimplifier.Build(mesh.Vertices, mesh.Indices, false), 512 * 1024);
        thread.Start();
        thread.Join();
        Assert.NotEmpty(levels);
    }

    [Fact]
    public void StillAirLeavesTheModelledPose()
    {
        var (scene, tree) = Planted(0f);
        scene.Update(0.5f);
        Assert.Equal(new Vector3(0f, 2f, 0f), At(tree, 2));
        Assert.Equal(new Vector3(0f, 1f, 2f), At(tree, 4));
    }

    [Fact]
    public void WindBendsTipsDownwindWithoutStretchingBones()
    {
        var (scene, tree) = Planted(1f);
        float lean = 0f, branchMoved = 0f;
        for (int i = 0; i < 200; i++)
        {
            scene.Update(0.05f);
            Assert.True(At(tree, 0).Length < 1e-5f, "the root moved");
            Assert.True(At(tree, 1).X < At(tree, 2).X, "the top leans further than the trunk below it");
            Assert.Equal(1f, (At(tree, 2) - At(tree, 1)).Length, 3);
            Assert.Equal(1f, (At(tree, 4) - At(tree, 3)).Length, 3);
            lean += At(tree, 2).X;
            branchMoved = MathF.Max(branchMoved, (At(tree, 4) - new Vector3(0f, 1f, 2f)).Length);
        }
        Assert.True(lean / 200f > 0.05f);
        Assert.True(branchMoved > 0.05f);
    }

    [Fact]
    public void TurningTheObjectDoesNotTurnTheWind()
    {
        var (scene, tree) = Planted(1f);
        tree.EulerAngles = new Vector3(0f, 90f, 0f);
        scene.Update(0.3f);
        var top = Vector3.TransformPosition(At(tree, 2), tree.Transform.WorldMatrix);
        Assert.True(top.X > 0.02f);
    }

    [Fact]
    public void TurningItOffRestoresTheModelledPose()
    {
        var (scene, tree) = Planted(1f);
        scene.Update(0.3f);
        tree.Foliage = null;
        Assert.Equal(new Vector3(0f, 2f, 0f), At(tree, 2));
    }

    [Fact]
    public void FarFoliageStandsStill()
    {
        var (scene, tree) = Planted(1f);
        scene.Update(0.3f);
        scene.ViewPosition = new Vector3(500f, 0f, 0f);
        scene.Update(0.3f);
        Assert.Equal(new Vector3(0f, 2f, 0f), At(tree, 2));
    }

    [Fact]
    public void MidDistanceFoliageIsPosedLessOften()
    {
        var (scene, tree) = Planted(1f);
        scene.ViewPosition = new Vector3(45f, 0f, 0f);
        int changes = 0;
        var last = At(tree, 2);
        for (int i = 0; i < 120; i++)   // one second at 120 frames
        {
            scene.Update(1f / 120f);
            if (At(tree, 2) != last) changes++;
            last = At(tree, 2);
        }
        Assert.InRange(changes, 10, 17);
    }

    [Fact]
    public void ACopyKeepsItsOwnSettings()
    {
        var (_, tree) = Planted(1f);
        tree.Foliage!.Flexibility = 2f;
        var copy = tree.Clone();
        Assert.Equal(2f, copy.Foliage!.Flexibility);
        Assert.NotSame(tree.Foliage, copy.Foliage);
    }
}
