using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Which objects share an instanced draw call. Only the grouping: nothing here needs a graphics context.</summary>
public class InstancingTests
{
    public InstancingTests() => Mesh.Headless = true;

    private static GameObject Cube(float x = 0f) => new(Primitives.Cube(1f), x, 0f, 0f);

    private static int Batches(params GameObject[] objects)
    {
        using var batcher = new InstanceBatcher();
        foreach (var obj in objects) Assert.True(batcher.Add(obj, null));
        return batcher.Pending.Count;
    }

    [Fact]
    public void CubesBuiltSeparatelyShareOneBatch()
    {
        var moved = Cube(3f);
        moved.RotateY(40f);
        moved.SetScale(2f);
        Assert.Equal(1, Batches(Cube(), moved));
    }

    [Fact]
    public void DifferentGeometryDoesNotShare() =>
        Assert.Equal(2, Batches(Cube(), new GameObject(Primitives.Cube(2f))));

    [Fact]
    public void DifferentLooksDoNotShare()
    {
        var red = Cube();
        red.Color = Color4.Red;
        var rough = Cube();
        rough.Material.Roughness = 0.9f;
        var twoSided = Cube();
        twoSided.CullFace = false;
        var unshaded = Cube();
        unshaded.ReceiveShadow = false;
        Assert.Equal(5, Batches(Cube(), red, rough, twoSided, unshaded));
    }

    [Fact]
    public void ShadowsIgnoreTheLookOfOpaqueSurfaces()
    {
        var red = Cube();
        red.Color = Color4.Red;
        using var batcher = new InstanceBatcher();
        batcher.AddDepth(Cube(), culling: false);
        batcher.AddDepth(red, culling: false);
        Assert.Equal(2, Assert.Single(batcher.Pending).Instances.Count);
    }

    [Fact]
    public void EditedMeshLeavesTheBatch()
    {
        var edited = Cube();
        var mesh = edited.Model.Parts[0].Mesh;
        Assert.Equal(1, Batches(Cube(), edited));
        mesh.Vertices[0].Position += Vector3.UnitY;
        mesh.UpdateVertices();
        Assert.Equal(2, Batches(Cube(), edited));
    }

    [Fact]
    public void CustomShadersWireframesAndHiddenObjectsAreNotBatched()
    {
        var custom = Cube();
        custom.SetShader("Pulse");
        var wire = Cube();
        wire.Wireframe = true;
        var hidden = Cube();
        hidden.Visible = false;
        Assert.False(InstanceBatcher.CanBatch(custom));
        Assert.False(InstanceBatcher.CanBatch(wire));
        Assert.False(InstanceBatcher.CanBatch(hidden));
    }
}
