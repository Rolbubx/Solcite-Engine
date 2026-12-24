// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;
using Xunit.Abstractions;
using static SolciteEngine.Tests.ClusterOcclusionTests;

namespace SolciteEngine.Tests;

/// <summary>
/// Clusters drawn by compute shaders and clusters that stream: the picture must stay that of the graphics card with
/// everything loaded.
/// </summary>
[Collection(RenderingCollection.Name)]
public class SoftwareRasterizerTests
{
    private readonly ITestOutputHelper _output;

    public SoftwareRasterizerTests(ITestOutputHelper output) => _output = output;

    private sealed record Frame(byte[] Pixels, int Triangles, int InSoftware, int Pending, long Used);

    /// <summary>The largest difference of each pixel, summed up: how many are off by more than 24 and 96 of 255, and the mean.</summary>
    private (int Some, int Much, double Mean) Differ(byte[] a, byte[] b, string what)
    {
        int some = 0, much = 0;
        long sum = 0;
        for (int p = 0; p < a.Length; p += 4)
        {
            int off = Math.Max(Math.Abs(a[p] - b[p]), Math.Max(Math.Abs(a[p + 1] - b[p + 1]), Math.Abs(a[p + 2] - b[p + 2])));
            sum += off;
            if (off > 24) some++;
            if (off > 96) much++;
        }
        var result = (some, much, sum / (a.Length / 4.0));
        _output.WriteLine($"{what}: {some} pixels off by more than 24, {much} by more than 96, mean {result.Item3:0.000}");
        Save(a, what + " a");
        Save(b, what + " b");
        return result;
    }

    /// <summary>With SOLCITE_TEST_PICTURES set to a folder, the pictures compared are kept there, as PPM.</summary>
    internal static void Save(byte[] rgba, string name)
    {
        if (Environment.GetEnvironmentVariable("SOLCITE_TEST_PICTURES") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name.Replace(' ', '-').Replace(',', '-') + ".ppm"));
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {Width} {Height} 255\n"));
        for (int y = Height - 1; y >= 0; y--)
            for (int x = 0; x < Width; x++) file.Write(rgba, (y * Width + x) * 4, 3);
    }

    private static List<Frame> Draw(Scene scene, List<View> views, Action<Renderer> set, int wait = 0, string? shaders = null)
    {
        using var renderer = new Renderer(shaders ?? Path.Combine(AppContext.BaseDirectory, "Shaders"), Width, Height)
        {
            AdaptiveQuality = false, LodPixelError = 0.05f,   // fine: this smooth shape would do with large triangles
            SoftwareRaster = false, GeometryStreaming = false,
        };
        set(renderer);
        using var target = Framebuffer.CreateColor(Width, Height, 0, hdr: false, DepthMode.None);
        renderer.Post.FinalTarget = target;
        var camera = new Camera(views[0].From, (float)Width / Height);
        var frames = new List<Frame>();
        foreach (var view in views)
        {
            camera.Position = view.From;
            camera.LookAt(view.At);
            renderer.Render(scene, camera);
            GL.Finish();
            if (wait > 0) Thread.Sleep(wait);
            var pixels = new byte[Width * Height * 4];
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.Handle);
            GL.ReadPixels(0, 0, Width, Height, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
            frames.Add(new(pixels, renderer.TrianglesDrawn, renderer.TrianglesInSoftware, renderer.Streamer?.Pending ?? 0,
                renderer.Streamer?.UsedBytes ?? 0));
        }
        Assert.Equal(ErrorCode.NoError, GL.GetError());
        return frames;
    }

    private static List<View> Still(View view, int frames) => Enumerable.Repeat(view, frames).ToList();

    /// <summary>A textured mesh close by: triangles of all sizes at once, some for each rasterizer, on one surface.</summary>
    private static Scene Textured()
    {
        var plain = ClusterLodTests.Torus();
        var vertices = plain.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++)
        {
            var p = vertices[i].Position;
            vertices[i].UV = new Vector2(p.X, p.Z) * 0.5f;
            vertices[i].Color = new Vector4(0.5f + 0.4f * MathF.Sin(p.X), 0.8f, 0.6f, 1f);
        }
        var mesh = new Mesh(vertices, plain.Indices);
        mesh.GenerateLods();
        var scene = Lit();
        for (int i = 0; i < 3; i++)
        {
            var copy = new GameObject(Model.FromMesh(mesh), new Vector3(i * 6f - 6f, 0f, i * -7f)) { Scale = new Vector3(1f + i * 0.2f) };
            copy.Rotate(Vector3.UnitX, 25f * i);
            copy.Material.DiffuseMap = Texture.Checkerboard(256, 8);
            scene.Add(copy);
        }
        scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(0f, -2f, 0f)) { Scale = new Vector3(40f, 0.2f, 40f) });
        return scene;
    }

    private static readonly View Near = new(new(3f, 5f, 11f), Vector3.Zero), Far = new(new(4f, 14f, 30f), Vector3.Zero);

    [GlTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SoftwareTrianglesLookLikeTheGraphicsCards(bool streaming, bool oneByOne)
    {
        WithAContext(() =>
        {
            using var scene = Textured();
            void Set(Renderer r) => (r.GeometryStreaming, r.FillGeometry, r.Instancing) = (streaming, streaming, !oneByOne);
            foreach (var (view, name) in new[] { (Near, "near"), (Far, "far") })
            {
                var hardware = Draw(scene, Still(view, 3), Set)[^1];
                var software = Draw(scene, Still(view, 3), r => { Set(r); r.SoftwareRaster = true; r.SoftwareTrianglePixels = 16f; })[^1];
                _output.WriteLine($"{software.InSoftware} of {software.Triangles} triangles in software, {hardware.Triangles} without");
                Assert.Equal(0, hardware.InSoftware);
                Assert.All(new[] { hardware, software }, f => Assert.Equal(streaming, f.Used > 0));
                Assert.InRange(software.InSoftware, software.Triangles / 4, software.Triangles);
                // Edges and steep places are shaded once instead of several times: a little different, never a hole
                var (some, much, mean) = Differ(hardware.Pixels, software.Pixels, $"software {name} {streaming} {oneByOne}");
                Assert.InRange(some, 0, Width * Height / 100);
                Assert.InRange(much, 0, Width * Height / 1000);
                Assert.InRange(mean, 0, 0.6);
            }
        });
    }

    [GlFact]
    public void ADriverThatRefusesTheShadersLeavesItToTheGraphicsCard()
    {
        string shaders = Path.Combine(Path.GetTempPath(), "solcite-shaders-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shaders);
        foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Shaders")))
            File.Copy(file, Path.Combine(shaders, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(shaders, "cluster_raster.comp"), "nonsense");
        try
        {
            WithAContext(() =>
            {
                using var scene = Textured();
                var usual = Draw(scene, Still(Near, 3), _ => { })[^1];
                var refused = Draw(scene, Still(Near, 3), r => r.SoftwareRaster = true, shaders: shaders)[^1];
                Assert.Equal(0, refused.InSoftware);
                Assert.InRange(Differ(usual.Pixels, refused.Pixels, "refused").Some, 0, 4);
            });
        }
        finally { Directory.Delete(shaders, true); }
    }

    [GlFact]
    public void EveryTriangleInSoftwareLeavesNoHoles()
    {
        WithAContext(() =>
        {
            using var scene = Lit();
            var mesh = Clustered();
            var torus = new GameObject(Model.FromMesh(mesh), Vector3.Zero);
            torus.Material.Unlit = true;
            scene.Add(torus);
            foreach (var view in new View[] { new(new(0f, 14f, 6f), Vector3.Zero), new(new(0f, 30f, 1f), Vector3.Zero), new(new(9f, 3f, 9f), Vector3.Zero) })
            {
                var hardware = Draw(scene, Still(view, 3), r => r.Post.Raw = true)[^1];
                var software = Draw(scene, Still(view, 3), r => { r.SoftwareRaster = true; r.SoftwareTrianglePixels = 16f; r.Post.Raw = true; })[^1];
                _output.WriteLine($"{software.InSoftware} of {software.Triangles}");
                Assert.InRange(software.InSoftware, software.Triangles / 4, software.Triangles);
                var (_, much, _) = Differ(hardware.Pixels, software.Pixels, $"flat {view.From.Y}");
                Assert.InRange(much, 0, 8);   // one colour on the sky: only the outline can differ at all
            }
        });
    }

    [GlFact]
    public void OcclusionStillChangesNothingWithSoftwareTriangles()
    {
        WithAContext(() =>
        {
            using var scene = BehindAWall();
            var views = new List<View>();
            for (int i = 0; i < 4; i++) views.Add(new(new(0f, 3f, 24f), new(0f, 1f, 0f)));
            for (int i = 1; i <= 8; i++) views.Add(new(new(i * 3.5f, 3f, 24f - i), new(0f, 1f, 0f)));
            for (int i = 0; i < 3; i++) views.Add(new(new(-4f, 5f, -34f), new(0f, 0f, 0f)));
            var with = Draw(scene, views, r => (r.SoftwareRaster, r.ClusterOcclusion, r.LodPixelError) = (true, true, 0.05f));
            var without = Draw(scene, views, r => (r.SoftwareRaster, r.ClusterOcclusion, r.LodPixelError) = (true, false, 0.05f));
            Assert.True(with.Sum(f => (long)f.InSoftware) > 0);
            Assert.True(with.Sum(f => (long)f.Triangles) < without.Sum(f => (long)f.Triangles));
            for (int i = 0; i < with.Count; i++)
            {
                var (some, _, _) = Differ(with[i].Pixels, without[i].Pixels, $"occlusion {i}");
                Assert.InRange(some, 0, 4);
            }
        });
    }

    [GlFact]
    public void AStreamedMeshSettlesOnTheSamePicture()
    {
        WithAContext(() =>
        {
            using var scene = Textured();
            // Clusters for all copies in every run: no whole level where one would do
            static void Clusters(Renderer r) => (r.SoftwareRaster, r.SoftwareTrianglePixels) = (true, 0.5f);
            var whole = Draw(scene, Still(Near, 3), Clusters)[^1];
            var atOnce = Draw(scene, Still(Near, 3), r => { Clusters(r); (r.GeometryStreaming, r.FillGeometry) = (true, true); });
            var overTime = Draw(scene, Still(Near, 40), r => { Clusters(r); r.GeometryStreaming = true; }, wait: 5);

            Assert.Equal(whole.Triangles, atOnce[^1].Triangles);
            Assert.Equal(whole.Triangles, overTime[^1].Triangles);
            _output.WriteLine($"{whole.Triangles}: {string.Join(" ", overTime.Take(12).Select(f => $"{f.Triangles}/{f.Pending}/{f.Used >> 10}K"))}");
            Assert.All(atOnce.Concat(overTime), f => Assert.True(f.Used > 0, "it streams"));
            Assert.True(overTime[1].Triangles < whole.Triangles, "it starts coarse");
            Assert.Equal(0, overTime[^1].Pending);
            Assert.InRange(Differ(whole.Pixels, atOnce[0].Pixels, "streamed at once").Some, 0, 60);
            Assert.InRange(Differ(whole.Pixels, overTime[^1].Pixels, "streamed over time").Some, 0, 60);
            Assert.True(overTime[^1].Used <= atOnce[^1].Used);
            _output.WriteLine($"pool {overTime[^1].Used >> 10} KB, everything around {atOnce[^1].Used >> 10} KB");
        });
    }

    [GlFact]
    public void APoolTooSmallShowsCoarserAndNeverHoles()
    {
        WithAContext(() =>
        {
            using var scene = new Scene();
            // Different meshes, so that they compete for the room
            for (int i = 0; i < 5; i++)
            {
                var mesh = ClusterLodTests.Torus(320 + i * 8, 100);
                mesh.GenerateLods();
                var torus = new GameObject(Model.FromMesh(mesh), new Vector3(i * 11f, 0f, 0f));
                torus.Material.Unlit = true;
                scene.Add(torus);
            }
            var views = new List<View>();
            // Stop by stop: what has just come into view takes a while to sharpen
            for (int i = 0; i < 180; i++) views.Add(new(new(i / 30 * 9f, 7f, 5f), new(i / 30 * 9f, 0f, 0f)));
            var whole = Draw(scene, views, r => r.LodPixelError = 0.1f);
            long most = 0;
            var small = Draw(scene, views, r => { (r.GeometryStreaming, r.LodPixelError) = (true, 0.1f); r.Streamer!.BudgetMegabytes = 3; }, wait: 2);
            for (int i = 0; i < views.Count; i++)
            {
                most = Math.Max(most, small[i].Used);
                if (i % 30 != 29) continue;
                // One flat colour: a coarser outline is off by a pixel or so, a hole would be much more
                Assert.InRange(Differ(whole[i].Pixels, small[i].Pixels, $"small pool {i}").Much, 0, Width * Height / 150);
            }
            _output.WriteLine($"at most {most >> 10} KB used");
            Assert.InRange(most, 1, 3L << 20);
        });
    }

    [GlFact]
    public void AMeshCanBeEditedAndTheSwitchesTurnedWhileItStreams()
    {
        WithAContext(() =>
        {
            using var scene = Lit();
            var mesh = Clustered();
            scene.Add(new GameObject(Model.FromMesh(mesh), Vector3.Zero));
            using var renderer = new Renderer(Path.Combine(AppContext.BaseDirectory, "Shaders"), Width, Height) { AdaptiveQuality = false };
            var camera = new Camera(new Vector3(0f, 6f, 10f), (float)Width / Height);
            camera.LookAt(Vector3.Zero);
            void Render() { for (int i = 0; i < 4; i++) renderer.Render(scene, camera); }

            Render();
            Assert.NotNull(mesh.Streamed);
            Assert.Single(renderer.Streamer!.Meshes);
            renderer.GeometryStreaming = false;
            Render();
            Assert.Null(mesh.Streamed);
            renderer.GeometryStreaming = true;
            Render();
            Assert.NotNull(mesh.Streamed);
            renderer.GpuClusters = false;
            Render();
            renderer.GpuClusters = true;
            Render();
            renderer.Resize(320, 200);
            Render();
            mesh.UpdateVertices();
            Assert.Null(mesh.Streamed);
            Render();
            Assert.Empty(renderer.Streamer.Meshes);
            mesh.GenerateLods();
            Render();
            Assert.NotNull(mesh.Streamed);
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        });
    }
}

/// <summary>As <see cref="GlFactAttribute"/>, with data.</summary>
public sealed class GlTheoryAttribute : TheoryAttribute
{
    public GlTheoryAttribute() => Skip = new GlFactAttribute().Skip;
}
