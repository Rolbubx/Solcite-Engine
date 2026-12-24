using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Fluid;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

public sealed class FluidTests
{
    static FluidTests() => Mesh.Headless = true;   // no graphics context here: meshes keep only their CPU data

    private static void Run(FluidVolume fluid, float seconds)
    {
        for (int i = 0; i < seconds * 60f; i++) fluid.Step();
    }

    private static Vector3 At(FluidVolume fluid, int x, int z, float y = 50f)
    {
        var c = fluid.ColumnCenter(x, z);
        return new Vector3(c.X, y, c.Y);
    }

    private static float Surface(FluidVolume fluid, int x, int z, float y = 50f) =>
        fluid.TryGetSurface(At(fluid, x, z, y), out float height) ? height : float.NaN;

    /// <summary>Hills and holes of up to a metre or so, the same every time.</summary>
    private static float Hills(float x, float z) =>
        0.6f * MathF.Sin(x * 0.9f) * MathF.Cos(z * 0.7f) + 0.3f * MathF.Sin(x * 2.3f + z * 1.7f);

    [Fact]
    public void Water_IsNeitherMadeNorLost()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 20f, 20f);
        fluid.SetGround(Hills);
        fluid.AddWater(new Vector3(3f, 5f, -2f), 40f, 1.5f);
        for (int i = 0; i < 1800; i++)
        {
            fluid.Step();
            if (i % 60 == 0) Assert.InRange(fluid.TotalVolume, 40f * 0.9999, 40f * 1.0001);
        }
    }

    [Fact]
    public void ADam_BreaksAndComesToRestLevel_ThenSleeps()
    {
        var fluid = new FluidVolume(0f, 10f, 0f, 16f, 4f) { Damping = 1f };
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < fluid.CellsX / 4; x++) fluid.AddWater(At(fluid, x, z), 2f * 0.0625f, 0f);

        Assert.Equal(0f, fluid.GetDepth(At(fluid, 40, 8)));
        Run(fluid, 1f);
        Assert.True(fluid.GetVelocity(At(fluid, 18, 8)).X > 0.5f);

        Run(fluid, 60f);
        for (int x = 0; x < fluid.CellsX; x += 7) Assert.Equal(10.5f, Surface(fluid, x, 8), 0.005f);
        Assert.Equal(0, fluid.AwakeTiles);
    }

    [Fact]
    public void StillWater_StaysStill_OverUnevenGround()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 12f, 12f);
        fluid.SetGround(Hills);
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < fluid.CellsX; x++)
        {
            var c = fluid.ColumnCenter(x, z);
            fluid.AddWater(At(fluid, x, z), MathF.Max(0.3f - Hills(c.X, c.Y), 0f) * 0.0625f, 0f);   // a lake with islands
        }
        for (int i = 0; i < 59; i++) fluid.Step();
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < fluid.CellsX; x++)
        {
            Assert.True(fluid.GetVelocity(At(fluid, x, z)).Length < 1e-3f);
            if (fluid.GetDepth(At(fluid, x, z)) > 0f) Assert.Equal(0.3f, Surface(fluid, x, z), 1e-4f);
        }
        Run(fluid, 1f);
        Assert.Equal(0, fluid.AwakeTiles);
    }

    [Theory]
    [InlineData(0.5f, 0.1f)]
    [InlineData(10f, 0.25f)]
    [InlineData(200f, 0.25f)]   // far deeper than the substeps allow for
    public void ItStaysStable_WithoutFriction_WhateverTheDepth(float depth, float cell)
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 48 * cell, 48 * cell, cell) { Friction = 0f, Damping = 0f };
        fluid.SetGround((x, z) => 0.3f * depth * Hills(x / cell * 0.3f, z / cell * 0.3f));
        float volume = depth * 24 * 24 * cell * cell;
        fluid.AddWater(new Vector3(0f, 1000f, 0f), volume, 12 * cell);
        Run(fluid, 30f);
        Assert.InRange(fluid.TotalVolume, volume * 0.9995, volume * 1.0005);
        for (int z = 0; z < 48; z++)
        for (int x = 0; x < 48; x++) Assert.InRange(fluid.GetDepth(At(fluid, x, z, 1000f)), 0f, depth * 3f);
    }

    [Fact]
    public void ADrop_SpreadsTheSameWayInEveryDirection_AcrossTiles()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 16f);   // 64 x 64: its middle is where four tiles meet
        fluid.AddWater(Vector3.Zero, 5f, 1f);
        for (int i = 0; i < 90; i++) fluid.Step();
        for (int z = 0; z < 64; z++)
        for (int x = 0; x < 64; x++)
        {
            float depth = fluid.GetDepth(At(fluid, x, z));
            Assert.Equal(depth, fluid.GetDepth(At(fluid, 63 - x, z)), 1e-3f);
            Assert.Equal(depth, fluid.GetDepth(At(fluid, z, x)), 1e-3f);
        }
    }

    [Fact]
    public void OneThreadOrMany_GivesTheSameWater()
    {
        FluidVolume Simulate(bool threads)
        {
            var fluid = new FluidVolume(0f, 0f, 0f, 32f, 32f) { Multithreaded = threads };
            fluid.SetGround(Hills);
            fluid.AddWater(new Vector3(2f, 5f, 1f), 150f, 3f);
            Run(fluid, 5f);
            return fluid;
        }
        var one = Simulate(false);
        var many = Simulate(true);
        Assert.True(many.AwakeTiles >= 16);
        for (int z = 0; z < one.CellsZ; z++)
        for (int x = 0; x < one.CellsX; x++) Assert.Equal(one.GetDepth(At(one, x, z)), many.GetDepth(At(many, x, z)));
    }

    [Fact]
    public void ABucket_StaysAPuddle_AndTheRestOfTheWorldSleeps()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 64f, 64f);
        fluid.AddWater(new Vector3(2f, 1f, 2f), 0.01f, 0.2f);
        int most = 0;
        for (int i = 0; i < 1200; i++)
        {
            fluid.Step();
            most = Math.Max(most, fluid.AwakeTiles);
        }
        Assert.InRange(most, 1, 9);   // of 256
        Assert.Equal(0, fluid.AwakeTiles);
        Assert.Equal(0.01, fluid.TotalVolume, 6);
    }

    [Fact]
    public void Digging_WakesTheWaterNextToIt()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 4f);
        // A wall on the border between two tiles, water on one side
        for (int z = 0; z < fluid.CellsZ; z++) fluid.SetColumn(32, z, ReadOnlySpan<FluidSpan>.Empty);
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < 32; x++) fluid.AddWater(At(fluid, x, z), 0.0625f, 0f);
        Run(fluid, 3f);
        Assert.Equal(0, fluid.AwakeTiles);
        Assert.Equal(0f, fluid.GetDepth(At(fluid, 40, 8)));

        fluid.SetColumn(32, 8, new[] { new FluidSpan(0f) });
        Run(fluid, 5f);
        Assert.True(fluid.GetDepth(At(fluid, 40, 8)) > 0.02f);
        Assert.Equal(32.0, fluid.TotalVolume, 2);
    }

    [Fact]
    public void ARisingWall_PushesTheWaterAside()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 4f, 4f);
        fluid.AddWater(Vector3.Zero, 8f, 4f);
        double before = fluid.TotalVolume;
        fluid.SetColumn(5, 5, ReadOnlySpan<FluidSpan>.Empty);
        Assert.Equal(before, fluid.TotalVolume, 4);
        Run(fluid, 1f);
        Assert.Equal(0f, fluid.GetDepth(At(fluid, 5, 5)));
        Assert.Equal(before, fluid.TotalVolume, 3);
    }

    [Fact]
    public void WaterUpstairs_PoursOverTheLedge_AndRunsUnderTheFloorItCameFrom()
    {
        // The left half has a floor 3 m up with a room under it, the right half is open ground
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 4f) { Damping = 1f };
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < 16; x++) fluid.SetColumn(x, z, new[] { new FluidSpan(0f, 2.8f), new FluidSpan(3f) });
        fluid.AddWater(At(fluid, 4, 8, 3.5f), 6f, 0.5f);
        Assert.True(fluid.GetDepth(At(fluid, 4, 8, 3.5f)) > 1f);
        Assert.Equal(0f, fluid.GetDepth(At(fluid, 4, 8, 1f)));

        Run(fluid, 120f);
        Assert.InRange(fluid.GetDepth(At(fluid, 4, 8, 3.5f)), 0f, 0.02f);
        float below = Surface(fluid, 2, 8, 1f), outside = Surface(fluid, 28, 8, 1f);
        Assert.InRange(outside, 0.17f, 0.19f);   // 6 m³ over 32 m²
        Assert.Equal(outside, below, 0.005f);
        Assert.Equal(6.0, fluid.TotalVolume, 2);
    }

    [Fact]
    public void WaterRisesOnTheOtherSideOfATunnel()
    {
        // Two open shafts joined by a tunnel 0.5 m high
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 1f) { Damping = 1f };
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 8; x < 24; x++) fluid.SetColumn(x, z, new[] { new FluidSpan(0f, 0.5f) });
        fluid.AddWater(At(fluid, 3, 1), 10f, 0.8f);
        Run(fluid, 60f);
        float left = Surface(fluid, 3, 1), right = Surface(fluid, 28, 1);
        Assert.True(right > 1f, $"{right}");
        Assert.Equal(left, right, 0.01f);
        Assert.Equal(0.5f, Surface(fluid, 16, 1));   // full to its ceiling, not above
    }

    [Fact]
    public void Sources_PourAndDrain_AtTheirRate()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 4f, 4f);
        var tap = new FluidSource { Position = new Vector3(1f, 1f, 1f), Rate = 0.5f };
        fluid.Sources.Add(tap);
        for (int i = 0; i < 600; i++) fluid.Step();
        Assert.Equal(5.0, fluid.TotalVolume, 2);

        tap.Rate = -0.2f;
        for (int i = 0; i < 300; i++) fluid.Step();
        Assert.Equal(4.0, fluid.TotalVolume, 2);
        double left = fluid.TotalVolume;
        tap.Enabled = false;
        Run(fluid, 1f);
        Assert.Equal(left, fluid.TotalVolume, 3);
        Assert.Equal(0f, fluid.AddWater(new Vector3(100f, 0f, 0f), 1f));
    }

    [Fact]
    public void Update_RunsFixedSteps_WhateverTheFrameRate()
    {
        FluidVolume Simulate(float frame, int frames)
        {
            var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f);
            fluid.AddWater(Vector3.Zero, 2f, 0.5f);
            for (int i = 0; i < frames; i++) fluid.Update(frame);
            return fluid;
        }
        var slow = Simulate(1f / 32f, 32);
        var fast = Simulate(1f / 128f, 128);
        Assert.Equal(slow.GetDepth(new Vector3(2f, 1f, 0f)), fast.GetDepth(new Vector3(2f, 1f, 0f)));
    }

    // ---- in a scene ----------------------------------------------------------------------------------

    private static GameObject Box(Scene scene, Vector3 center, Vector3 size, float turn = 0f, CollisionMode mode = CollisionMode.Mesh)
    {
        var box = new GameObject(Primitives.Cube(1f), center) { Collision = mode, Scale = size };
        if (turn != 0f) box.RotateY(turn);
        scene.Add(box);
        return box;
    }

    private static (Scene scene, FluidVolume fluid) World(float size = 8f, float ground = 0f)
    {
        var scene = new Scene { Simulate = true };
        var fluid = new FluidVolume(0f, ground, 0f, size, size);
        scene.Add(fluid);
        return (scene, fluid);
    }

    private static void Run(Scene scene, float seconds)
    {
        for (int i = 0; i < seconds * 60f; i++) scene.Update(FluidVolume.FixedDelta);
    }

    /// <summary>Four walls around the middle, each side 4 m long, turned by some degrees.</summary>
    private static void Basin(Scene scene, float thickness, float turn)
    {
        for (int i = 0; i < 4; i++)
        {
            var side = Vector3.Transform(new Vector3(2f, 5f, 0f), Quaternion.FromAxisAngle(Vector3.UnitY, MathHelper.DegreesToRadians(turn + i * 90f)));
            Box(scene, side, new Vector3(thickness, 10f, 4f + thickness), turn + i * 90f);
        }
    }

    [Theory]
    [InlineData(0.5f, 0f)]
    [InlineData(0.1f, 0f)]
    [InlineData(0.03f, 0f)]    // a glass pane between two columns
    [InlineData(0.03f, 45f)]
    [InlineData(0.1f, 17f)]
    [InlineData(0.01f, 71f)]
    public void Walls_HoldWater_HoweverThin_AndWhicheverWayTheyStand(float thickness, float turn)
    {
        var (scene, fluid) = World(12f);
        fluid.Damping = 1f;
        Basin(scene, thickness, turn);
        scene.Update(0f);
        fluid.AddWater(new Vector3(0f, 0.5f, 0f), 12f, 1f);
        Run(scene, 20f);
        float level = 12f / ((4f - thickness) * (4f - thickness));   // or a bit more: a thin wall takes a column's width
        Assert.InRange(fluid.GetDepth(new Vector3(0f, 0.5f, 0f)), level * 0.95f, level * 1.2f);
        for (int i = 0; i < 16; i++)
        {
            var outside = Vector3.Transform(new Vector3(4f, 0.5f, 0f), Quaternion.FromAxisAngle(Vector3.UnitY, i * MathF.Tau / 16f));
            Assert.Equal(0f, fluid.GetDepth(outside));
        }
        Assert.Equal(12.0, fluid.TotalVolume, 2);
    }

    [Fact]
    public void ThickBlocks_AreNotMadeFatter()
    {
        var (scene, fluid) = World();
        Box(scene, new Vector3(0f, 1f, 0f), new Vector3(1f, 2f, 1f));   // 4 x 4 columns
        scene.Update(0f);
        fluid.AddWater(new Vector3(3f, 0.5f, 3f), 1f);
        int solid = 0;
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < fluid.CellsX; x++)
        {
            var c = fluid.ColumnCenter(x, z);
            // A spoonful at ground level only finds a floor there if the column is open below the top of the block
            if (fluid.AddWater(new Vector3(c.X, 0.1f, c.Y), 1e-5f, 0f) == 0f) solid++;
        }
        Assert.Equal(16, solid);
    }

    [Fact]
    public void ARoofInTheRain_KeepsTheRoomDry()
    {
        // A thin slab at 40 degrees, wider than the room under it
        var (scene, fluid) = World(12f);
        var roof = Box(scene, new Vector3(0f, 4f, 0f), new Vector3(6f, 0.05f, 12f));
        roof.RotateZ(40f);
        for (int i = -1; i <= 1; i += 2) fluid.Sources.Add(new FluidSource { Position = new Vector3(i * 1.5f, 8f, 0f), Rate = 0.02f, Radius = 0.4f });
        for (int i = 0; i < 300; i++)
        {
            scene.Update(FluidVolume.FixedDelta);
            // Until it has run down and off the low edge, nothing may drip through
            if (i < 60) Assert.Equal(0f, fluid.GetDepth(new Vector3(0f, 0.1f, 0f)));
        }
        Assert.InRange(fluid.GetDepth(new Vector3(1.5f, 8f, 0f)), 1e-4f, 0.2f);
        Assert.Equal(0.2, fluid.TotalVolume, 3);
    }

    [Fact]
    public void OpeningADoor_LetsTheWaterOut()
    {
        var (scene, fluid) = World();
        Box(scene, new Vector3(0f, 5f, -2.5f), new Vector3(0.2f, 10f, 3f));
        Box(scene, new Vector3(0f, 5f, 2.5f), new Vector3(0.2f, 10f, 3f));
        var door = Box(scene, new Vector3(0f, 5f, 0f), new Vector3(0.2f, 10f, 2f));
        scene.Update(0f);
        fluid.AddWater(new Vector3(-2f, 0.5f, 0f), 16f, 1.5f);
        Run(scene, 10f);
        Assert.Equal(0f, fluid.GetDepth(new Vector3(2f, 0.5f, 0f)));

        door.Enabled = false;
        Run(scene, 20f);
        Assert.InRange(fluid.GetDepth(new Vector3(2f, 0.5f, 0f)), 0.2f, 0.3f);
        Assert.Equal(16.0, fluid.TotalVolume, 2);
    }

    [Fact]
    public void ABlockLoweredIntoAPool_RaisesTheWater_AndLosesNone()
    {
        var (scene, fluid) = World();
        fluid.Damping = 1f;
        var block = Box(scene, new Vector3(0f, 6f, 0f), new Vector3(4f, 3f, 4f));
        scene.Update(0f);
        fluid.AddWater(new Vector3(3f, 0.1f, 3f), 64f, 0.8f);
        Run(scene, 30f);
        Assert.Equal(1f, Surface(fluid, 2, 2, 1f), 0.02f);

        for (int i = 0; i < 240; i++)
        {
            block.Y -= 4.5f / 240f;
            scene.Update(FluidVolume.FixedDelta);
        }
        Run(scene, 30f);
        Assert.Equal(64.0, fluid.TotalVolume, 1);
        Assert.Equal(64f / 48f, Surface(fluid, 2, 2, 1f), 0.03f);   // it stands on 16 of the 64 m²

        block.Y = 1.5f + 6f;   // and out again at once
        Run(scene, 30f);
        Assert.Equal(1f, Surface(fluid, 16, 16, 1f), 0.02f);
        Assert.Equal(64.0, fluid.TotalVolume, 1);
    }

    [Fact]
    public void ABlockDroppedInAtOnce_PushesTheWaterOutEvenly()
    {
        var (scene, fluid) = World();
        scene.Update(0f);
        fluid.AddWater(Vector3.Zero, 64f, 20f);
        double before = fluid.TotalVolume;
        Box(scene, new Vector3(0f, 1.5f, 0f), new Vector3(2f, 3f, 2f));
        scene.Update(0f);
        Assert.Equal(before, fluid.TotalVolume, 3);
        Assert.Equal(0f, fluid.GetDepth(At(fluid, 16, 16)));
        Assert.Equal(1f + 64f / 32f, fluid.GetDepth(At(fluid, 11, 16)), 1e-3f);   // 64 columns' water over the 32 around them
        Assert.Equal(1f + 64f / 32f, fluid.GetDepth(At(fluid, 20, 16)), 1e-3f);
    }

    [Fact]
    public void Terrain_HoldsWater_AndDiggingMovesOnlyWhatIsNear()
    {
        var (scene, fluid) = World(32f, -10f);
        var land = new Terrain(40f, 40f, 80);
        scene.Add(land);
        land.CarveBasin(new Vector3(-8f, 0f, 0f), 4f, 4f, -2f);
        scene.Update(0f);
        fluid.AddWater(new Vector3(-8f, 0f, 0f), 15f, 1f);
        Run(scene, 30f);
        float level = Surface(fluid, 32, 64);
        Assert.InRange(level, -1.8f, -0.2f);
        Assert.Equal(0f, fluid.GetDepth(new Vector3(0f, 1f, 0f)));

        var world = new FluidWorld(scene);
        world.Sync();
        Assert.Equal(64, world.TilesShaped);
        world.Sync();
        Assert.Equal(0, world.TilesShaped);
        // Before the brush stroke ends, so while sculpting
        for (int i = 0; i < 30; i++) land.Sculpt(TerrainBrush.Lower, new Vector3(-2f, 0f, 0f), 4f, 6f, 1f / 30f);
        land.Apply();
        world.Sync();
        Assert.InRange(world.TilesShaped, 4, 16);
        Run(scene, 30f);
        Assert.True(fluid.GetDepth(new Vector3(-2f, 1f, 0f)) > 0.1f);   // it ran over into the new hole
        Assert.Equal(15.0, fluid.TotalVolume, 2);
    }

    [Fact]
    public void SwimmersAndBodies_AreNoWalls()
    {
        var (scene, fluid) = World();
        Box(scene, new Vector3(-2f, 0.5f, 0f), Vector3.One).AddScript<Rigidbody>();
        Box(scene, new Vector3(2f, 0.5f, 0f), Vector3.One).AddScript<Buoyancy>();
        Box(scene, new Vector3(0f, 0.5f, 2f), Vector3.One, mode: CollisionMode.None);
        var lift = Box(scene, new Vector3(0f, 0.5f, -2f), Vector3.One);
        lift.AddScript<Rigidbody>().IsKinematic = true;
        new FluidWorld(scene).Sync();
        fluid.AddWater(Vector3.Zero, 16f, 20f);
        Assert.True(fluid.GetDepth(new Vector3(-2f, 0.1f, 0f)) > 0f);
        Assert.True(fluid.GetDepth(new Vector3(2f, 0.1f, 0f)) > 0f);
        Assert.True(fluid.GetDepth(new Vector3(0f, 0.1f, 2f)) > 0f);
        Assert.Equal(0f, fluid.GetDepth(new Vector3(0f, 0.1f, -2f)));
    }

    [Fact]
    public void ItOnlyRuns_WhileTheSceneDoes()
    {
        var (scene, fluid) = World();
        scene.Simulate = false;
        fluid.Sources.Add(new FluidSource { Position = Vector3.Zero, Rate = 1f });
        Run(scene, 1f);
        Assert.Equal(0.0, fluid.TotalVolume);
        scene.Simulate = true;
        Run(scene, 1f);
        Assert.Equal(1.0, fluid.TotalVolume, 1);
        scene.Clear();
        Assert.Empty(scene.Fluids);
    }

    // ---- what the renderer takes from it -------------------------------------------------------------------

    private static void Uploaded(FluidVolume fluid)
    {
        foreach (var tiles in fluid.Solver.Tiles)
            foreach (var tile in tiles) tile.WaterChanged = tile.SpacesChanged = false;
    }

    private static List<(int x0, int z0, int x1, int z1)> Changed(FluidVolume fluid, bool spaces)
    {
        var areas = new List<(int x0, int z0, int x1, int z1)>();
        FluidRenderer.Changed(fluid.Solver, 0, all: false, spaces, areas);
        return areas;
    }

    [Fact]
    public void Drawing_SendsOnlyWhatChanged()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 32f, 32f);   // 8 x 8 tiles
        fluid.Step();
        Uploaded(fluid);
        Assert.Empty(Changed(fluid, spaces: false));

        fluid.SetColumn(20, 40, stackalloc[] { new FluidSpan(0.5f) });   // tile (1, 2)
        Assert.Equal(new[] { (17, 33, 33, 49) }, Changed(fluid, spaces: true));
        Uploaded(fluid);

        fluid.AddWater(At(fluid, 8, 8), 0.1f, 0f);
        fluid.AddWater(At(fluid, 120, 120), 0.1f, 0f);
        Assert.Equal(new[] { (1, 1, 17, 17), (113, 113, 129, 129) }, Changed(fluid, spaces: false));   // not all that lies between
        Assert.Empty(Changed(fluid, spaces: true));
    }

    /// <summary>What the graphics card has must always be what the simulation has, also after the water fell asleep.</summary>
    [Fact]
    public void Drawing_NeverMissesAChange()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 24f, 24f) { Damping = 1f };
        fluid.SetGround(Hills);
        fluid.AddWater(new Vector3(-6f, 5f, 4f), 12f, 1f);
        fluid.Step();
        Uploaded(fluid);
        var sent = (float[])fluid.Solver.Layers[0].Depth.Clone();
        for (int i = 0; i < 2400; i++)
        {
            fluid.Step();
            if (i == 1500) fluid.RemoveWater(new Vector3(-6f, 5f, 4f), 2f, 1f);
            var depth = fluid.Solver.Layers[0].Depth;
            foreach (var (x0, z0, x1, z1) in Changed(fluid, spaces: false))
                for (int z = z0; z < z1; z++) Array.Copy(depth, z * fluid.Solver.Stride + x0, sent, z * fluid.Solver.Stride + x0, x1 - x0);
            Uploaded(fluid);
            Assert.True(depth.AsSpan().SequenceEqual(sent), $"step {i}");
        }
    }

    [Fact]
    public void Drawing_FindsLedges_ButNotSlopesOrWalls()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 16f);   // 64 x 64 columns
        fluid.SetGround((x, _) => x * 0.5f);
        Assert.False(FluidRenderer.HasLedge(fluid, 0, 1, 1));

        fluid.SetColumn(20, 20, stackalloc[] { new FluidSpan(10f) });
        Assert.True(FluidRenderer.HasLedge(fluid, 0, 1, 1));
        Assert.False(FluidRenderer.HasLedge(fluid, 0, 2, 1));

        fluid.SetColumn(20, 20, default);   // solid all the way up
        Assert.False(FluidRenderer.HasLedge(fluid, 0, 1, 1));
    }

    // ---- things in the water -------------------------------------------------------------------------------

    /// <summary>A pool of 8 x 8 m filled to 2 m, with a crate over it.</summary>
    private static (Scene scene, FluidVolume fluid, GameObject crate, Rigidbody body) Pool(Action<Rigidbody>? configure = null, float y = 2.5f)
    {
        var scene = new Scene { Simulate = true };
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f) { Damping = 1f };
        fluid.AddWater(Vector3.Zero, 128f, 20f);
        scene.Add(fluid);
        var floor = new GameObject(Primitives.Cube(1f), 0f, -0.5f, 0f) { Scale = new Vector3(40f, 1f, 40f) };
        scene.Add(floor);
        var crate = new GameObject(Primitives.Cube(1f), 0f, y, 0f);
        var body = crate.AddScript<Rigidbody>();
        configure?.Invoke(body);
        scene.Add(crate);
        return (scene, fluid, crate, body);
    }

    [Theory]
    [InlineData(0.5f, 1f)]
    [InlineData(0.5f, 500f)]   // how heavy it is makes no difference
    [InlineData(0.2f, 30f)]
    [InlineData(0.9f, 30f)]
    public void ABody_FloatsAsDeepAsItsDensity(float density, float mass)
    {
        var (scene, fluid, crate, _) = Pool(b => (b.FloatDensity, b.Mass, b.LockRotation) = (density, mass, true));
        Run(scene, 12f);
        Assert.Equal(2f + 0.5f - density, crate.Position.Y, 0.05f);
        Assert.Equal(128.0, fluid.TotalVolume, 1);
    }

    [Fact]
    public void ABody_Sinks_WhenDense_AndIgnoresTheWater_WithoutADensity()
    {
        var (scene, _, crate, _) = Pool(b => b.FloatDensity = 3f);
        Run(scene, 0.5f);
        Assert.True(crate.Position.Y > 0.9f);   // slower than through the air
        Run(scene, 6f);
        Assert.Equal(0.5f, crate.Position.Y, 0.05f);

        (scene, _, crate, _) = Pool(b => b.FloatDensity = 0f);
        Run(scene, 0.8f);
        Assert.Equal(0.5f, crate.Position.Y, 0.05f);
    }

    [Fact]
    public void ABody_AlsoFloatsInALake()
    {
        var scene = new Scene { Simulate = true };
        scene.Add(new Water(0f, 3f, 0f, 20f, 20f));
        var crate = new GameObject(Primitives.Cube(1f), 0f, 5f, 0f);
        crate.AddScript<Rigidbody>();
        scene.Add(crate);
        Run(scene, 10f);
        Assert.Equal(3f, crate.Position.Y, 0.05f);
    }

    [Fact]
    public void ABody_StaysPut_WhenAFlatRaftLiesLevel_AndSleeps_UntilTheWaterRises()
    {
        var (scene, fluid, raft, body) = Pool();
        raft.Destroy();
        raft = new GameObject(Primitives.Cube(1f), 0f, 2.2f, 0f) { Scale = new Vector3(2f, 0.4f, 2f) };
        raft.Rotation = Quaternion.FromAxisAngle(Vector3.UnitX, 0.3f);
        body = raft.AddScript<Rigidbody>();
        scene.Add(raft);
        Run(scene, 30f);
        Assert.True(Vector3.Transform(Vector3.UnitY, raft.Rotation).Y > 0.999f);
        Assert.Equal(2f, raft.Position.Y, 0.05f);
        Assert.True(body.IsSleeping);

        fluid.AddWater(Vector3.Zero, 32f, 20f);
        Run(scene, 10f);
        Assert.Equal(2.5f, raft.Position.Y, 0.05f);
    }

    [Fact]
    public void ACurrent_TakesBodiesAlong()
    {
        var scene = new Scene { Simulate = true };
        var fluid = new FluidVolume(0f, 0f, 0f, 24f, 2f);
        fluid.SetGround((x, _) => 1f - x * 0.03f);
        fluid.CollideWithScene = false;
        fluid.Sources.Add(new FluidSource { Position = new Vector3(-11f, 5f, 0f), Rate = 2f, Radius = 0.8f });
        fluid.Sources.Add(new FluidSource { Position = new Vector3(11f, 5f, 0f), Rate = -20f, Radius = 0.8f });
        scene.Add(fluid);
        Run(scene, 20f);
        var flow = fluid.GetVelocity(new Vector3(0f, 2f, 0f));
        Assert.True(flow.X > 0.5f);

        fluid.TryGetSurface(new Vector3(-5f, 5f, 0f), out float surface);
        var barrel = new GameObject(Primitives.Cube(1f), -5f, surface, 0f) { Scale = new Vector3(0.3f) };
        var body = barrel.AddScript<Rigidbody>();
        body.FloatDensity = 0.3f;
        scene.Add(barrel);
        Run(scene, 4f);
        Assert.InRange(body.Velocity.X, flow.X * 0.6f, flow.X * 1.4f);
        Assert.True(barrel.Position.X > -3.5f);
    }

    [Fact]
    public void AFallingBody_MakesWaves_AndNoWaterIsLost()
    {
        var (scene, fluid, _, _) = Pool(y: 6f);
        Run(scene, 0.3f);
        Assert.Equal(0, fluid.Solver.Layers[0].FlowX.Count(q => MathF.Abs(q) > 0.01f));
        Run(scene, 1f);
        Assert.True(MathF.Abs(fluid.GetVelocity(new Vector3(0.9f, 3f, 0f)).X) > 0.02f);
        Run(scene, 20f);
        Assert.Equal(128.0, fluid.TotalVolume, 1);
    }

    [Fact]
    public void PushAndSplash_MoveTheWater_WithinItsWalls()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f);
        fluid.AddWater(Vector3.Zero, 32f, 20f);
        fluid.SetColumn(20, 16, default);   // a pillar in the way
        fluid.Push(new Vector3(0f, 1f, 0f), new Vector2(2f, 0f), 1.5f);
        fluid.Splash(new Vector3(3.9f, 1f, 3.9f), 5f, 2f);        // against the border
        fluid.Splash(new Vector3(100f, 1f, 0f), 5f, 2f);           // outside
        fluid.Splash(new Vector3(float.NaN, 1f, 0f), 5f, 2f);
        fluid.Step();
        Assert.True(fluid.GetVelocity(new Vector3(-0.3f, 1f, 0f)).X > 1f);
        double volume = fluid.TotalVolume;
        for (int i = 0; i < 300; i++) fluid.Step();
        Assert.Equal(volume, fluid.TotalVolume, 2);
        Assert.All(fluid.Solver.Layers[0].Depth, d => Assert.True(d >= 0f && d < 10f));
    }

    [Fact]
    public void TheHighestWater_Counts_WhateverItsKind()
    {
        var scene = new Scene();
        Assert.False(scene.TryGetWater(Vector3.Zero, out _, out _));
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f);
        fluid.AddWater(Vector3.Zero, 64f, 20f);
        scene.Add(fluid);
        scene.Add(new Water(0f, 0.5f, 0f, 20f, 20f) { UnderwaterDepth = 2f });
        Assert.True(scene.TryGetWater(new Vector3(0f, 0.2f, 0f), out float surface, out _));
        Assert.Equal(1f, surface, 0.001f);
        Assert.True(scene.TryGetWater(new Vector3(8f, 0.2f, 0f), out surface, out _));
        Assert.Equal(0.5f, surface, 0.001f);
        Assert.False(scene.TryGetWater(new Vector3(8f, -3f, 0f), out _, out _));   // in the cellar
        Assert.Same(fluid, scene.FluidAt(Vector3.UnitY));
        Assert.Null(scene.FluidAt(new Vector3(8f, 1f, 0f)));
    }

    // ---- the editor ----------------------------------------------------------------------------------

    [Fact]
    public void SavedWater_ComesBackWhereItWas_OnSeveralLayers()
    {
        var fluid = new FluidVolume(3f, 2f, -4f, 8f, 6f);
        fluid.SetGround((x, z) => 2f + Hills(x, z) + 1f);
        for (int x = 8; x < 16; x++)
        for (int z = 4; z < 12; z++) fluid.SetColumn(x, z, new[] { new FluidSpan(2.1f, 3f), new FluidSpan(4f) });
        fluid.AddWater(At(fluid, 10, 6, 2.2f), 1f, 1f);
        fluid.AddWater(At(fluid, 10, 6), 2f, 1f);
        Run(fluid, 2f);

        var copy = new FluidVolume(3f, 2f, -4f, 8f, 6f);
        copy.LoadWater(fluid.SaveWater());
        Assert.Equal(fluid.TotalVolume, copy.TotalVolume, 0.002);
        for (int z = 0; z < fluid.CellsZ; z++)
        for (int x = 0; x < fluid.CellsX; x++)
        foreach (float y in new[] { 2.2f, 50f })
        {
            if (fluid.GetDepth(At(fluid, x, z, y)) < 0.001f) continue;
            Assert.Equal(Surface(fluid, x, z, y), Surface(copy, x, z, y), 0.001f);
        }
        Assert.Equal(fluid.SaveWater(), copy.SaveWater());
    }

    [Fact]
    public void DamagedOrForeignWater_IsRefused_AndNothingChanges()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f);
        fluid.AddWater(new Vector3(0f, 1f, 0f), 2f);
        string saved = fluid.SaveWater();
        var other = new FluidVolume(0f, 0f, 0f, 8f, 9f);
        other.AddWater(new Vector3(0f, 1f, 0f), 1f);

        Assert.Throws<InvalidDataException>(() => other.LoadWater(saved));
        Assert.ThrowsAny<Exception>(() => fluid.LoadWater(saved[..(saved.Length / 8 * 4)]));
        Assert.Equal(1f, other.TotalVolume, 0.001);
        Assert.Equal(2f, fluid.TotalVolume, 0.001);
    }

    [Fact]
    public void MovingAndResizing_LeavesTheWaterWhereItIsInTheWorld()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 16f);
        fluid.Fill(new Vector3(0f, 1f, 0f), 1f);
        fluid.AddWater(new Vector3(6f, 5f, 6f), 3f, 0.5f);
        float tall = fluid.GetDepth(new Vector3(6f, 50f, 6f));

        fluid.Width = 24f;
        fluid.Position = new Vector3(4f, 0f, 0f);
        Assert.Equal((96, 64), (fluid.CellsX, fluid.CellsZ));
        Assert.Equal(new Vector3(-8f, 0f, -8f), fluid.Corner);
        Assert.Equal(256f + 3f, fluid.TotalVolume, 0.01);
        Assert.Equal(tall, fluid.GetDepth(new Vector3(6f, 50f, 6f)));
        Assert.Equal(0f, fluid.GetDepth(new Vector3(12f, 50f, 0f)));

        fluid.Position = new Vector3(12f, 0f, 0f);   // from x = 0 on
        Assert.Equal(128f + 3f, fluid.TotalVolume, 0.01);

        // Lower: the water comes down onto the new ground
        fluid.CollideWithScene = true;
        fluid.Position = new Vector3(12f, -1f, 0f);
        Assert.Equal(1f, Surface(fluid, 0, 0), 0.001f);

        fluid.Width = 1e9f;
        Assert.Equal(FluidVolume.MaxCells, fluid.CellsX);
    }

    [Fact]
    public void Fill_FillsOnlyTheHollow_ToTheLevel_AndDrainEmptiesIt()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 8f);
        fluid.SetGround((x, z) => MathF.Abs(x) < 0.5f ? 2f : 0f);   // a wall between two basins
        float added = fluid.Fill(new Vector3(-4f, 0.1f, 0f), 1f);

        Assert.Equal(7.5f * 8f, added, 0.01f);
        Assert.Equal(1f, Surface(fluid, 2, 2), 0.001f);
        Assert.Equal(0f, fluid.GetDepth(new Vector3(4f, 1f, 0f)));
        Run(fluid, 2f);
        Assert.Equal(0, fluid.AwakeTiles);   // it was level already
        Assert.Equal(0f, fluid.Fill(new Vector3(-4f, 0.1f, 0f), 0.5f));

        fluid.Fill(new Vector3(4f, 0.1f, 0f), 0.5f);
        Assert.Equal(60f, fluid.Drain(new Vector3(-4f, 0.1f, 0f)), 0.01f);
        Assert.Equal(30f, fluid.TotalVolume, 0.01);
        fluid.Clear();
        Assert.Equal(0, fluid.TotalVolume);
    }

    [Fact]
    public void ARay_FindsTheSurface_AndMissesDryGround()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 8f);
        fluid.SetGround((x, z) => MathF.Abs(x) < 0.5f ? 2f : 0f);
        fluid.Fill(new Vector3(-4f, 0.1f, 0f), 1f);

        Assert.True(fluid.Raycast(new Ray(new Vector3(-4f, 11f, 0f), -Vector3.UnitY), 100f, out float down));
        Assert.Equal(10f, down, 0.01f);
        var slanted = new Vector3(1f, -1f, 0f).Normalized();
        Assert.True(fluid.Raycast(new Ray(new Vector3(-8f, 5f, 0f), slanted), 100f, out float distance));
        Assert.Equal(4f * MathF.Sqrt(2f), distance, 0.02f);
        Assert.False(fluid.Raycast(new Ray(new Vector3(4f, 11f, 0f), -Vector3.UnitY), 100f, out _));
        Assert.False(fluid.Raycast(new Ray(new Vector3(-4f, 11f, 0f), -Vector3.UnitY), 5f, out _));
        Assert.False(fluid.Raycast(new Ray(new Vector3(40f, 11f, 0f), -Vector3.UnitY), 100f, out _));
    }

    [Fact]
    public void WhileEditing_TheWaterMeetsTheGround_AndSettles_WithTheSourcesClosed()
    {
        var scene = new Scene { Simulate = false };
        scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(0f, 0.5f, 0f)) { Scale = new Vector3(4f, 1f, 4f) });
        var fluid = new FluidVolume(0f, 0f, 0f, 16f, 16f) { Damping = 1f };
        fluid.Sources.Add(new FluidSource { Position = new Vector3(5f, 1f, 5f), Rate = 1f });
        fluid.AddWater(new Vector3(6f, 1f, 6f), 120f, 2f);
        scene.Add(fluid);

        scene.Update(1f / 60f);
        Assert.Equal(0f, fluid.Position.Y);
        Assert.True(fluid.GetDepth(new Vector3(6f, 1f, 6f)) > 1f);   // nobody edits: it stands as it was

        scene.EditWater = scene.HoldWater = true;
        for (int i = 0; i < 60; i++) scene.Update(1f / 60f);
        Assert.True(fluid.GetDepth(new Vector3(6f, 1f, 6f)) > 1f);

        scene.HoldWater = false;
        for (int i = 0; i < 1800; i++) scene.Update(1f / 60f);
        Assert.Equal(120f, fluid.TotalVolume, 0.05);
        Assert.Equal(0.5f, fluid.GetDepth(new Vector3(-6f, 1f, -6f)), 0.01f);   // 120 m³ over 256 m² less the crate
        Assert.True(fluid.GetDepth(new Vector3(0f, 1.5f, 0f)) < 0.01f);   // only wet on top

        // Moved to where the crate is not: the ground is read again
        fluid.Position = new Vector3(20f, 0f, 0f);
        fluid.Position = Vector3.Zero;
        scene.Update(1f / 60f);
        fluid.AddWater(new Vector3(0f, 2f, 0f), 0.1f, 0.2f);
        Assert.True(fluid.TryGetSurface(new Vector3(0f, 2f, 0f), out float onTop) && onTop > 1f);
    }

    [Fact]
    public void DisabledWater_IsNotThere()
    {
        var scene = new Scene();
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f) { Enabled = false };
        fluid.AddWater(new Vector3(0f, 1f, 0f), 5f, 1f);
        scene.Add(fluid);
        string before = fluid.SaveWater();
        for (int i = 0; i < 30; i++) scene.Update(1f / 60f);
        Assert.Null(scene.FluidAt(new Vector3(0f, 1f, 0f)));
        Assert.Equal(before, fluid.SaveWater());
    }

    [Fact]
    public void CapturedWater_ComesBackAfterAResize()
    {
        var fluid = new FluidVolume(0f, 0f, 0f, 8f, 8f);
        fluid.AddWater(new Vector3(0f, 1f, 0f), 5f, 1f);
        var before = fluid.CaptureWater();
        fluid.SetBox(new Vector3(9f, 1f, 0f), 4f, 4f, 0.5f);   // what a script may do while playing
        fluid.RestoreWater(before);
        Assert.Equal((32, 32, Vector3.Zero), (fluid.CellsX, fluid.CellsZ, fluid.Position));
        Assert.Equal(5.0, fluid.TotalVolume, 0.01);
        Assert.Same(before, fluid.CaptureWater());
    }
}
