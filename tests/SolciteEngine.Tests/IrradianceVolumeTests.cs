using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

public sealed class IrradianceVolumeTests
{
    [Fact]
    public void ProbesCoverTheBox_AtTheWantedSpacing()
    {
        var volume = new IrradianceVolume(new Vector3(0f, 3f, 0f)) { Size = new Vector3(16f, 6f, 8f), Spacing = 2f };
        Assert.Equal(new Vector3i(9, 4, 5), volume.ProbeCounts);
        Assert.Equal(new Vector3(-8f, 0f, -4f), volume.ProbePosition(0, 0, 0));
        Assert.Equal(new Vector3(8f, 6f, 4f), volume.ProbePosition(8, 3, 4));
    }

    [Fact]
    public void ProbeCount_IsLimited()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(1000f), Spacing = 0.1f };
        var counts = volume.ProbeCounts;
        Assert.True(counts.X * counts.Y * counts.Z <= IrradianceVolume.MaxProbes);
        Assert.InRange(counts.X, 2, IrradianceVolume.MaxProbesPerSide);
    }

    [Fact]
    public void Intensity_AppliesToTheViewOnly()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { Intensity = 3f };
        Assert.Equal(1f, volume.IntensityFor(capturing: true));   // or it would multiply at every bounce
        Assert.Equal(3f, volume.IntensityFor(capturing: false));
    }

    [Fact]
    public void Weight_IsFullInside_AndFadesOverOneSpacing()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(8f), Spacing = 2f };
        Assert.Equal(1f, volume.WeightAt(Vector3.Zero));
        Assert.Equal(1f, volume.WeightAt(new Vector3(4f, 0f, 0f)));
        Assert.Equal(0.5f, volume.WeightAt(new Vector3(5f, 0f, 0f)), 3);
        Assert.Equal(0f, volume.WeightAt(new Vector3(0f, -7f, 0f)));
    }

    [Fact]
    public void Updates_SlowDownOnceSettled_AndSpeedUpAfterAChange()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(4f), Spacing = 2f, ProbesPerFrame = 3, IdleInterval = 4 };
        int total = 27;
        int settle = total * IrradianceVolume.SettleRounds / 3;
        for (int i = 0; i < settle; i++) Assert.Equal(3, volume.TakeBudget(1, 0f));
        volume.Ready = true;

        int idle = Enumerable.Range(0, 40).Sum(_ => volume.TakeBudget(1, 0f));
        Assert.Equal(10, idle);   // one probe every fourth frame
        Assert.Equal(3, volume.TakeBudget(2, 0f));
    }

    [Fact]
    public void Updates_StopFarFromTheCamera()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { UpdateDistance = 60f };
        Assert.Equal(0, volume.TakeBudget(1, 61f));
        Assert.True(volume.TakeBudget(1, 59f) > 0);
        volume.UpdateDistance = 0f;
        Assert.True(volume.TakeBudget(1, 1000f) > 0);
    }

    [Fact]
    public void Signature_ChangesWithLightsAndNearbyObjectsOnly()
    {
        Mesh.Headless = true;
        var scene = new Scene();
        var light = new PointLight(new Vector3(0f, 2f, 0f));
        scene.PointLights.Add(light);
        var near = new GameObject(Primitives.Cube()) { Name = "near" };
        var far = new GameObject(Primitives.Cube()) { Name = "far" };
        far.Transform.Position = new Vector3(200f, 0f, 0f);
        var objects = new[] { near, far };
        var volume = new IrradianceVolume(Vector3.Zero);
        int Signature() => IrradianceSignature.Of(scene, objects, volume, shadows: true);

        int first = Signature();
        Assert.Equal(first, Signature());
        far.Transform.Position = new Vector3(210f, 0f, 0f);
        Assert.Equal(first, Signature());

        near.Transform.Position = new Vector3(1f, 0f, 0f);
        int moved = Signature();
        Assert.NotEqual(first, moved);
        light.Intensity = 2f;
        Assert.NotEqual(moved, Signature());
    }

    [Fact]
    public void SmallObjects_AreLeftOutOfProbePictures_UnlessTheyGlow()
    {
        Mesh.Headless = true;
        var pebble = new GameObject(Primitives.Cube(0.1f));
        Assert.False(Renderer.TooSmallForProbe(pebble, new Vector3(1f, 0f, 0f)));
        Assert.True(Renderer.TooSmallForProbe(pebble, new Vector3(10f, 0f, 0f)));
        pebble.Material.Emissive = OpenTK.Mathematics.Color4.White;
        Assert.False(Renderer.TooSmallForProbe(pebble, new Vector3(10f, 0f, 0f)));
    }
}
