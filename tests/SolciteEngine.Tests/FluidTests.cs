using OpenTK.Mathematics;
using SolciteEngine.Core.Fluid;

namespace SolciteEngine.Tests;

public sealed class FluidTests
{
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
}
