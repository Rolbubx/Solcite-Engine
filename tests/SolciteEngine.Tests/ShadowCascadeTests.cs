using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SolciteEngine.Core;
using SolciteEngine.Effects;
using SolciteEngine.Utils;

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

    [Fact]
    public void FarCascades_TakeTurns()
    {
        for (long frame = 0; frame < 16; frame++)
        {
            Assert.True(ShadowMap.IsDue(0, frame) && ShadowMap.IsDue(1, frame));
            Assert.Equal(frame % 2 == 0, ShadowMap.IsDue(2, frame));
            Assert.Equal(frame % 4 == 1, ShadowMap.IsDue(3, frame));
            Assert.False(ShadowMap.IsDue(2, frame) && ShadowMap.IsDue(3, frame), "never both in one frame");
        }
    }

    [Fact]
    public void AKeptCascade_CoversOnlyWhileItsSliceStaysNear()
    {
        const float texel = 0.1f;
        float radius = texel * Tile / 2;
        var centre = new Vector3(3f, -4f, 20f);
        Assert.True(ShadowMap.Covers(texel, centre, texel, centre + new Vector3(radius * 0.02f, 0f, 0f), Tile));
        Assert.False(ShadowMap.Covers(texel, centre, texel, centre + new Vector3(radius * 0.04f, 0f, 0f), Tile));
        Assert.False(ShadowMap.Covers(texel, centre, texel, centre + new Vector3(0f, 0f, radius * 0.04f), Tile));
        Assert.False(ShadowMap.Covers(texel, centre, texel * 1.01f, centre, Tile));   // another field of view or distance
    }
}

public sealed class DynamicResolutionTests
{
    // A GPU whose time is partly the pixels and partly not (shadows, probes)
    private static float Run(DynamicResolution resolution, int frames, float pixels, float fixedCost, Action<float>? each = null)
    {
        for (int i = 0; i < frames; i++)
        {
            resolution.Report(fixedCost + pixels * resolution.Scale * resolution.Scale, resolution.Scale);
            each?.Invoke(resolution.Scale);
        }
        return resolution.Scale;
    }

    [Fact]
    public void TooSlow_LowersInSmallStepsUntilItFitsAndStaysThere()
    {
        var resolution = new DynamicResolution();
        float previous = 1f;
        int changes = 0;
        Run(resolution, 600, pixels: 20f, fixedCost: 3f, scale =>
        {
            Assert.InRange(MathF.Abs(scale - previous), 0f, 0.1001f);   // no jumps
            if (scale != previous) changes++;
            previous = scale;
        });
        Assert.InRange(3f + 20f * previous * previous, 0f, resolution.BudgetMilliseconds);
        Assert.InRange(changes, 1, 4);   // and no going back and forth
    }

    [Fact]
    public void RoomToSpare_ReturnsToFullSize()
    {
        var resolution = new DynamicResolution();
        Assert.Equal(resolution.MinScale, Run(resolution, 200, pixels: 60f, fixedCost: 0f), 3);
        Assert.Equal(1f, Run(resolution, 1000, pixels: 8f, fixedCost: 0f), 3);
    }

    [Fact]
    public void ASlowFrameNowAndThen_ChangesNothing()
    {
        var resolution = new DynamicResolution();
        for (int i = 0; i < 200; i++) resolution.Report(i % 8 == 0 ? 40f : 10f, resolution.Scale);
        Assert.Equal(1f, resolution.Scale);
    }

    [Fact]
    public void AnswersForAnotherScale_AreLeftOut()
    {
        var resolution = new DynamicResolution();
        for (int i = 0; i < 100; i++) resolution.Report(40f, 0.8f);
        Assert.Equal(1f, resolution.Scale);
    }
}

/// <summary>Kept cascades and a scaled-up scene must look like every cascade drawn and the scene at full size.</summary>
[Collection(RenderingCollection.Name)]
public sealed class FrameRateRenderingTests
{
    private const int Width = 320, Height = 200;
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public FrameRateRenderingTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    [GlFact]
    public void KeptCascades_ShowThePictureOfCascadesDrawnEveryFrame()
    {
        WithAContext(() =>
        {
            using var scene = Sunlit(out var box);
            using var every = Make(r => r.StaggeredShadows = false);
            using var kept = Make(_ => { });
            var camera = View();
            using var target = Framebuffer.CreateColor(Width, Height, 0, hdr: false, DepthMode.None);

            var drawn = new List<int>();
            for (int i = 0; i < 24; i++)
            {
                if (i is >= 8 and < 16) box.Transform.Position += new Vector3(0.4f, 0f, 0f);   // something moves
                if (i >= 16) camera.Position += new Vector3(0.05f, 0f, -0.05f);               // the camera walks
                if (i == 20) scene.Sun!.TimeOfDay += 1f;                                      // the sun moves
                var whole = Draw(every, scene, camera, target);
                var other = Draw(kept, scene, camera, target);
                drawn.Add(kept.ShadowCascadesDrawn);
                Assert.InRange(Differing(whole, other), 0, i < 16 ? 0 : Width * Height / 200);
            }
            _output.WriteLine(string.Join(' ', drawn));
            Assert.Equal(4, drawn[0]);
            Assert.All(drawn.Skip(1).Take(7), count => Assert.InRange(count, 2, 3));   // nothing moves
            Assert.Equal(4, drawn[20]);
        });
    }

    [GlFact]
    public void ASceneScaledUp_LooksLikeTheFullOneAndChangesScaleQuietly()
    {
        WithAContext(() =>
        {
            using var scene = Sunlit(out _);
            using var target = Framebuffer.CreateColor(Width, Height, 0, hdr: false, DepthMode.None);
            var camera = View();

            using var full = Make(r => r.Post.Add(new TaaEffect()));
            using var scaled = Make(r =>
            {
                r.Post.Add(new TaaEffect());
                r.Resolution.Enabled = true;
            });
            void Fix(float scale) => (scaled.Resolution.MinScale, scaled.Resolution.MaxScale) = (scale, scale);

            byte[] whole = null!, small = null!;
            Fix(0.6f);
            for (int i = 0; i < 48; i++) (whole, small) = (Draw(full, scene, camera, target), Draw(scaled, scene, camera, target));
            Assert.Equal(0.6f, scaled.RenderScale, 3);
            double error = Mean(whole, small);
            _output.WriteLine($"mean difference from full size: {error:0.00}");
            Assert.InRange(error, 0, 4);

            // From one scale to another the picture does not flash: the history carries over
            foreach (float scale in new[] { 0.7f, 0.85f, 1f, 0.9f, 0.6f })
            {
                Fix(scale);
                var after = Draw(scaled, scene, camera, target);
                double step = Mean(small, after);
                _output.WriteLine($"to {scale}: {step:0.00}");
                Assert.InRange(step, 0, 2);
                for (int i = 0; i < 16; i++) small = Draw(scaled, scene, camera, target);
            }

            scaled.Resolution.Enabled = false;
            Draw(scaled, scene, camera, target);
            Assert.Equal(1f, scaled.RenderScale);
        });
    }

    private static Renderer Make(Action<Renderer> set)
    {
        var renderer = new Renderer(Path.Combine(AppContext.BaseDirectory, "Shaders"), Width, Height) { AdaptiveQuality = false };
        set(renderer);
        return renderer;
    }

    private static Camera View()
    {
        var camera = new Camera(new Vector3(6f, 7f, 14f), (float)Width / Height);
        camera.LookAt(new Vector3(0f, 0f, -4f));
        return camera;
    }

    // A checkered ground and boxes from near to far, so that every cascade has shadows
    private static Scene Sunlit(out GameObject moving)
    {
        var scene = new Scene { Sun = new Sun { TimeOfDay = 10f, Intensity = 2f } };
        var ground = new GameObject(Primitives.Plane(200f, 200f, 1), 0, 0, 0) { CastShadow = false };
        ground.SetTexture(Texture.Checkerboard(256, 16, (200, 200, 200), (90, 95, 90)));
        scene.Add(ground);
        for (int i = 0; i < 24; i++) scene.Add(new GameObject(Primitives.Cube(2f), new Vector3((i % 4 - 1.5f) * 5f, 1f, -i * 4f)));
        moving = new GameObject(Primitives.Cube(1f), new Vector3(-3f, 3f, 2f));
        scene.Add(moving);
        return scene;
    }

    private static byte[] Draw(Renderer renderer, Scene scene, Camera camera, Framebuffer target)
    {
        renderer.Post.FinalTarget = target;
        renderer.Render(scene, camera);
        var pixels = new byte[Width * Height * 4];
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.Handle);
        GL.ReadPixels(0, 0, Width, Height, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
        Assert.Equal(ErrorCode.NoError, GL.GetError());
        return pixels;
    }

    private static int Differing(byte[] a, byte[] b)
    {
        int count = 0;
        for (int i = 0; i < a.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 12) count++;
        return count;
    }

    private static double Mean(byte[] a, byte[] b) =>
        a.Zip(b).Where((_, i) => i % 4 != 3).Average(p => (double)Math.Abs(p.First - p.Second));

    private static void WithAContext(Action test)
    {
        GLFWProvider.CheckForMainThread = false;
        using var window = new NativeWindow(new NativeWindowSettings
        {
            StartVisible = false, ClientSize = new Vector2i(16, 16), APIVersion = new Version(4, 3),
            Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
        });
        window.MakeCurrent();
        Mesh.Headless = false;   // other tests leave it on; see RenderingCollection
        try { test(); }
        finally { Mesh.Headless = true; }
    }
}
