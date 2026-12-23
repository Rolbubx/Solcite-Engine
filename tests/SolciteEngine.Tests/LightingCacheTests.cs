// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>The CPU side of SAAIL's lighting cache: what has to be drawn or lit again.</summary>
public sealed class LightingCacheTests
{
    public LightingCacheTests() => Mesh.Headless = true;

    [Theory]
    [InlineData(SaailQuality.Low)]
    [InlineData(SaailQuality.Medium)]
    [InlineData(SaailQuality.High)]
    public void EveryBrick_IsLitOnceARound(SaailQuality quality)
    {
        var bricks = new FieldBricks();
        bricks.Reset(SaailGrids.CountsFor(quality));
        for (int level = 0; level < SaailGrids.Levels; level++) bricks.Follow(level, new Vector3i(-3, 5, level));
        int step = LightingCache.StepThrough(bricks.Total);
        var seen = new HashSet<FieldBricks.Brick>();
        for (int i = 0, at = 0; i < bricks.Total; i++, at = (at + step) % bricks.Total) seen.Add(bricks.BrickAt(at));
        Assert.Equal(bricks.Total, seen.Count);
        Assert.All(seen, b => Assert.InRange(b.At.X, -3, -4 + bricks.Counts.X));
    }

    [Fact]
    public void ASurface_ReachesOnlyTheBricksItTouches()
    {
        var bricks = new FieldBricks();
        bricks.Reset(new Vector3i(4, 4, 4));
        for (int level = 0; level < SaailGrids.Levels; level++) bricks.Follow(level, Vector3i.Zero);
        bricks.Take(Vector3.Zero, _ => 2f, int.MaxValue, new List<FieldBricks.Brick>());
        // The brick of probe 1 goes from 1 to 3 m
        bricks.Mark(new Aabb(new Vector3(1.9f), new Vector3(2.1f)), 0, 2f, Vector3i.Zero, reach: 0.04f);
        Assert.Equal(1, bricks.DirtyCount);
        // A floor right between two layers of them belongs to both
        bricks.Mark(new Aabb(new Vector3(1.9f, 3f, 1.9f), new Vector3(2.1f, 3f, 2.1f)), 0, 2f, Vector3i.Zero, reach: 0.04f);
        Assert.Equal(2, bricks.DirtyCount);
    }

    [Fact]
    public void Bodies_ReportMovesColoursAndGlow_ButNothingAtRest()
    {
        var box = new GameObject(Primitives.Cube(1f), new Vector3(5f, 0f, 0f));
        var glass = new GameObject(Primitives.Cube(1f), Vector3.Zero);
        glass.Material.Color = new Color4(1f, 1f, 1f, 0.5f);
        var all = new List<GameObject> { box, glass };
        var bodies = new SurfaceBodies();
        void Look() => bodies.Look(all, Array.Empty<Terrain>());

        Look();
        Assert.Same(box, Assert.Single(bodies.Bodies).Object);
        Assert.Single(bodies.Changes);
        Look();
        Assert.Empty(bodies.Changes);

        box.Material.Color = Color4.Red;
        Look();
        Assert.Equal(5f, Assert.Single(bodies.Changes).Center.X);
        box.Material.Emissive = Color4.White;
        Look();
        Assert.Single(bodies.Changes);

        box.Position += Vector3.UnitX;
        Look();
        Assert.Equal(new[] { 5f, 6f }, bodies.Changes.Select(c => c.Center.X));

        box.Visible = false;
        Look();
        Assert.Equal(6f, Assert.Single(bodies.Changes).Center.X);
        Assert.Empty(bodies.Bodies);
    }

    [Fact]
    public void ATerrain_ReportsOnlyWhatWasSculptedOrPainted()
    {
        var land = new Terrain(100f, 100f, 50);
        var all = new List<GameObject> { land.Object };
        var bodies = new SurfaceBodies();
        bodies.Look(all, new[] { land });
        Assert.Equal(100f, Assert.Single(bodies.Changes).Size.X, 0.01f);
        bodies.Look(all, new[] { land });
        Assert.Empty(bodies.Changes);

        land.Paint(new Vector3(20f, 0f, 0f), 5f, Color4.Red, 1f, 1f);
        land.Apply();
        bodies.Look(all, new[] { land });
        var painted = Assert.Single(bodies.Changes);
        Assert.InRange(painted.Size.X, 4f, 16f);
        Assert.Equal(20f, painted.Center.X, 1f);

        land.Sculpt(TerrainBrush.Raise, new Vector3(-20f, 0f, 0f), 5f, 3f, 1f);
        land.Apply();
        bodies.Look(all, new[] { land });
        var raised = Assert.Single(bodies.Changes);
        Assert.InRange(raised.Size.X, 4f, 16f);
        Assert.True(raised.Max.Y > 0.5f && raised.Min.Y <= 0f);
    }

    [Fact]
    public void ACollisionShape_IsNotSolidForTheLight()
    {
        var scene = new Scene { Simulate = false };
        var shape = new GameObject(Primitives.Cube(1f), Vector3.Zero) { IsCollisionShape = true };
        scene.Add(shape);
        Assert.False(FieldBodies.Belongs(shape));
        scene.ShowCollisionShapes = true;
        Assert.True(FieldBodies.Belongs(shape));
    }
}
