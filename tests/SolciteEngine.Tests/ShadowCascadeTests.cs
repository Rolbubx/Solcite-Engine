using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

public sealed class ShadowCascadeTests
{
    private const int Tile = 2048;
    private static readonly Vector3 SunDirection = Vector3.Normalize(new Vector3(-0.4f, -1f, -0.3f));

    private static Camera View(Vector3 position, float yaw = -90f, float pitch = -15f) =>
        new(position, 16f / 9f) { Yaw = yaw, Pitch = pitch };

    private static (Matrix4[] Matrices, float[] Texels) Fit(Camera camera, float distance = 150f)
    {
        var matrices = new Matrix4[ShadowMap.Cascades];
        var texels = new float[ShadowMap.Cascades];
        ShadowMap.Fit(SunDirection, camera, distance, Tile, matrices, texels, new float[ShadowMap.Cascades]);
        return (matrices, texels);
    }

    private static Vector3 Project(Matrix4 matrix, Vector3 p) => Vector4.TransformRow(new Vector4(p, 1f), matrix).Xyz;

    [Fact]
    public void Splits_GrowAndEndAtTheShadowDistance()
    {
        var ends = ShadowMap.Splits(0.1f, 500f, 150f);
        Assert.Equal(ShadowMap.Cascades, ends.Length);
        Assert.Equal(150f, ends[^1], 2);
        float previous = 0.1f, previousLength = 0f;
        foreach (float end in ends)
        {
            Assert.True(end - previous > previousLength, "each slice is longer than the one before");
            previousLength = end - previous;
            previous = end;
        }
    }

    [Fact]
    public void Splits_NeverGoPastTheCamerasFarPlane()
    {
        Assert.Equal(80f, ShadowMap.Splits(0.1f, 80f, 150f)[^1], 2);
        Assert.Equal(1.5f, ShadowMap.Splits(0.1f, 500f, 0f)[^1], 2);   // at least a metre of shadows
    }

    [Fact]
    public void Texels_KeepTheirSizeAndPlaceAsTheCameraMovesAndTurns()
    {
        var (first, texels) = Fit(View(new Vector3(3f, 2f, 5f)));
        var (moved, movedTexels) = Fit(View(new Vector3(4.237f, 2.11f, 3.69f), yaw: -47f, pitch: 8f));
        var fixedPoint = new Vector3(1.234f, 0f, -2.345f);
        for (int i = 0; i < ShadowMap.Cascades; i++)
        {
            Assert.Equal(texels[i], movedTexels[i]);
            // A point of the world moves across the shadow map by whole texels: its place within a texel stays
            var shift = (Project(moved[i], fixedPoint) - Project(first[i], fixedPoint)).Xy * (Tile * 0.5f);
            Assert.InRange(MathF.Abs(shift.X - MathF.Round(shift.X)), 0f, 0.02f);
            Assert.InRange(MathF.Abs(shift.Y - MathF.Round(shift.Y)), 0f, 0.02f);
        }
    }

    [Theory]
    [InlineData(-90f, -15f)]
    [InlineData(20f, 60f)]
    [InlineData(135f, -89f)]
    public void EveryCascade_CoversItsSliceOfTheView(float yaw, float pitch)
    {
        var camera = View(new Vector3(-12f, 7f, 31f), yaw, pitch);
        var (matrices, _) = Fit(camera);
        var ends = ShadowMap.Splits(camera.Near, camera.Far, 150f);
        float tan = MathF.Tan(MathHelper.DegreesToRadians(camera.Fov) * 0.5f);
        var right = camera.Right;
        var up = camera.Up;

        float start = camera.Near;
        for (int i = 0; i < ShadowMap.Cascades; i++)
        {
            foreach (float d in new[] { start, ends[i] })
            foreach (float sx in new[] { -1f, 1f })
            foreach (float sy in new[] { -1f, 1f })
            {
                var corner = camera.Position + camera.Front * d + right * (sx * d * tan * camera.AspectRatio) + up * (sy * d * tan);
                var p = Project(matrices[i], corner);
                // sun_shadow.glsl uses a cascade up to 1% of the tile from its edge
                Assert.InRange(p.X, -0.98f, 0.98f);
                Assert.InRange(p.Y, -0.98f, 0.98f);
                Assert.InRange(p.Z, -1f, 1f);
            }
            start = ends[i];
        }
    }

    [Theory]
    [InlineData(0.4f, 0.4f)]
    [InlineData(-1f, 0f)]
    [InlineData(50f, Sun.MaxShadowSoftness)]
    [InlineData(float.NaN, 0f)]
    public void Softness_StaysInItsRange(float set, float expected) =>
        Assert.Equal(expected, new Sun { ShadowSoftness = set }.ShadowSoftness);

    [Fact]
    public void Softness_IsOffByDefault() => Assert.Equal(0f, new Sun().ShadowSoftness);
}
