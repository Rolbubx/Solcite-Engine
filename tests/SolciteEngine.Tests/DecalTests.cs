using OpenTK.Mathematics;
using SolciteEngine.Scripting;
using Xunit;

namespace SolciteEngine.Tests;

public class DecalTests
{
    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True((expected - actual).Length < 1e-4f, $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(0f, 1f, 0f)]    // floor
    [InlineData(0f, 0f, 1f)]    // wall facing +Z
    [InlineData(-1f, 0f, 0f)]   // wall facing -X
    [InlineData(0f, -1f, 0f)]   // ceiling
    [InlineData(0.3f, 0.8f, -0.5f)]
    public void OrientationPointsTheProjectionAlongTheNormal(float x, float y, float z)
    {
        var normal = Vector3.Normalize(new Vector3(x, y, z));
        Near(normal, Vector3.Transform(Vector3.UnitY, Decal.Orientation(normal)));
    }

    [Fact]
    public void SpinTurnsTheImageAroundTheNormalOnly()
    {
        var normal = Vector3.UnitZ;
        var spun = Decal.Orientation(normal, spin: 90f);
        Near(normal, Vector3.Transform(Vector3.UnitY, spun));
        // The image's width (local X) is turned a quarter round the normal: it no longer lies along world X
        var width = Vector3.Transform(Vector3.UnitX, spun);
        Assert.True(MathF.Abs(Vector3.Dot(width, Vector3.UnitX)) < 1e-4f);
        Assert.True(MathF.Abs(Vector3.Dot(width, normal)) < 1e-4f);
    }

    [Fact]
    public void AWallDecalReadsUpright()
    {
        // On a wall facing +Z, the image's top (local -Z) points up and its width (local X) to the right (+X)
        var q = Decal.Orientation(Vector3.UnitZ);
        Near(Vector3.UnitY, Vector3.Transform(-Vector3.UnitZ, q));
        Near(Vector3.UnitX, Vector3.Transform(Vector3.UnitX, q));
    }

    [Fact]
    public void ADecalWithALifetimeFadesOutAtTheEnd()
    {
        var decal = new Decal { Lifetime = 10f, FadeOut = 2f };
        Assert.Equal(1f, decal.Fade);
        decal.OnUpdate(7f);
        Assert.Equal(1f, decal.Fade);
        decal.OnUpdate(2f);   // 1 s left of a 2 s fade
        Assert.Equal(0.5f, decal.Fade, 3);
    }

    [Fact]
    public void ADecalWithoutALifetimeStays()
    {
        var decal = new Decal();
        decal.OnUpdate(1000f);
        Assert.Equal(1f, decal.Fade);
    }
}
