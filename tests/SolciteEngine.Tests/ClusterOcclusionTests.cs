// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Runs alone: it uploads meshes, so <see cref="Mesh.Headless"/> must stay off while it does.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RenderingCollection
{
    public const string Name = "Rendering";
}

/// <summary>Leaving hidden clusters out (the two Hi-Z passes) changes nothing in the picture.</summary>
[Collection(RenderingCollection.Name)]
public class ClusterOcclusionTests
{
    internal const int Width = 640, Height = 360;

    /// <summary>A camera: where it stands and what it looks at.</summary>
    internal readonly record struct View(Vector3 From, Vector3 At);

    [GlFact]
    public void LeavingOutBackFacingClustersChangesNothingEither()
    {
        WithAContext(() =>
        {
            using var scene = BehindAWall();
            // A mirrored copy turns its triangles round; a double-sided one must keep its backs
            var copies = scene.Roots.ToList();
            copies[0].Scale = new Vector3(-0.7f, 0.7f, 0.7f);
            copies[1].CullFace = false;
            var views = new List<View>();
            for (int i = 0; i < 6; i++) views.Add(new(new(i * 3f, 9f, 20f - i), new(0f, 0f, -6f)));
            for (int i = 0; i < 3; i++) views.Add(new(new(-4f, 5f, -34f), new(0f, 0f, 0f)));
            // GPU clusters with and without, then the CPU path, without occlusion so that the cones alone are seen
            foreach (bool gpu in new[] { true, false })
            {
                var with = Draw(scene, views, r => (r.GpuClusters, r.ClusterOcclusion, r.ClusterConeCulling) = (gpu, false, true));
                var without = Draw(scene, views, r => (r.GpuClusters, r.ClusterOcclusion, r.ClusterConeCulling) = (gpu, false, false));
                Same(with, without, gpu ? "cones, GPU" : "cones, CPU");
                Assert.True(with.Sum(f => (long)f.Triangles) < without.Sum(f => (long)f.Triangles) * 9 / 10,
                    $"{with.Sum(f => (long)f.Triangles)} triangles with cones, {without.Sum(f => (long)f.Triangles)} without");
            }
        });
    }

    /// <summary>Hard edges everywhere leave no whole-mesh level: the clusters' triangles must reach the GPU all the same.</summary>
    [GlFact]
    public void AMeshWithClustersButNoWholeLevelsShows()
    {
        WithAContext(() =>
        {
            using var scene = new Scene();
            var mesh = ClusterLodTests.FlatTorus();
            mesh.GenerateLods();
            Assert.Empty(mesh.Lods);
            scene.Add(new GameObject(Model.FromMesh(mesh), Vector3.Zero));
            var views = new List<View> { new(new(0f, 9f, 14f), Vector3.Zero) };
            foreach (bool gpu in new[] { true, false })
            {
                var frame = Draw(scene, views, r => r.GpuClusters = gpu)[0];
                var p = frame.Pixels;
                int lit = 0;
                for (int i = 0; i < p.Length; i += 4)
                    if (p[i] != p[0] || p[i + 1] != p[1] || p[i + 2] != p[2]) lit++;
                Assert.True(lit > Width * Height / 20, $"{lit} pixels show the mesh");
            }
        });
    }

    [GlFact]
    public void ThePictureIsTheSameWithAndWithoutIt()
    {
        WithAContext(() =>
        {
            // Standing still behind a wall, then walking past its end, then jumping to the other side of it
            using (var scene = BehindAWall())
            {
                var views = new List<View>();
                for (int i = 0; i < 6; i++) views.Add(new(new(0f, 3f, 24f), new(0f, 1f, 0f)));
                for (int i = 1; i <= 12; i++) views.Add(new(new(i * 2.5f, 3f, 24f - i), new(0f, 1f, 0f)));
                for (int i = 0; i < 4; i++) views.Add(new(new(-4f, 5f, -34f), new(0f, 0f, 0f)));
                for (int i = 0; i < 4; i++) views.Add(new(new(0f, 3f, 24f), new(0f, 1f, 0f)));
                Compare(scene, views, "behind a wall");
            }

            // Inside the tube of a big torus, going round it: the camera is within the mesh's box the whole way
            using (var scene = InsideAMesh())
            {
                var views = new List<View>();
                for (int i = 0; i < 20; i++)
                {
                    float a = i < 6 ? 0f : (i - 5) * 0.12f;
                    var from = new Vector3(MathF.Cos(a) * 20f, 0f, MathF.Sin(a) * 20f);
                    var ahead = new Vector3(MathF.Cos(a + 0.5f) * 20f, 0f, MathF.Sin(a + 0.5f) * 20f);
                    views.Add(new(from, ahead));
                }
                Compare(scene, views, "inside a mesh");
            }
        });
    }

    internal static void WithAContext(Action test)
    {
        GLFWProvider.CheckForMainThread = false;
        using var window = new NativeWindow(new NativeWindowSettings
        {
            StartVisible = false, ClientSize = new Vector2i(Width, Height), APIVersion = new Version(4, 3),
            Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
        });
        window.MakeCurrent();
        Mesh.Headless = false;
        try { test(); }
        finally { Mesh.Headless = true; }
    }

    /// <summary>A mesh big enough for clusters. Each scene has its own: a scene frees its meshes when it goes.</summary>
    internal static Mesh Clustered()
    {
        var mesh = ClusterLodTests.Torus();
        mesh.GenerateLods();
        return mesh;
    }

    internal static Scene Lit() => new()
    {
        Sun = new Sun { TimeOfDay = 14f, Latitude = 45f, Declination = 20f, Intensity = 2.2f },
    };

    internal static Scene BehindAWall()
    {
        var torus = Clustered();
        var scene = Lit();
        for (int x = -2; x <= 2; x++)
            for (int z = 0; z < 3; z++)
                scene.Add(new GameObject(torus, new Vector3(x * 9f, 1f, -4f - z * 6f)) { Scale = new Vector3(0.7f) });
        scene.Add(new GameObject(torus, new Vector3(-7f, 0f, 10f)) { Scale = new Vector3(0.4f) });
        scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(0f, 2f, 4f)) { Scale = new Vector3(34f, 14f, 1f) });
        return scene;
    }

    internal static Scene InsideAMesh()
    {
        var torus = Clustered();
        var scene = Lit();
        // Scaled five times: its tube is a round corridor of radius 5 about the circle of radius 20
        var corridor = new GameObject(torus, Vector3.Zero) { Scale = new Vector3(5f) };
        corridor.CullFace = false;   // seen from within
        scene.Add(corridor);
        for (int i = 0; i < 8; i++)
        {
            float a = i * 0.4f + 0.2f;
            scene.Add(new GameObject(torus, new Vector3(MathF.Cos(a) * 20f, -2f, MathF.Sin(a) * 20f)) { Scale = new Vector3(0.45f) });
        }
        return scene;
    }

    /// <summary>Draws the views one after the other, with the occlusion passes and without, and compares every frame.</summary>
    private static void Compare(Scene scene, List<View> views, string what)
    {
        var with = Draw(scene, views, r => r.ClusterOcclusion = true);
        var without = Draw(scene, views, r => r.ClusterOcclusion = false);
        Same(with, without, what);
        // And clusters really were left out
        Assert.True(with.Sum(f => (long)f.Triangles) < without.Sum(f => (long)f.Triangles) * 9 / 10,
            $"{what}: {with.Sum(f => (long)f.Triangles)} triangles with cluster occlusion, {without.Sum(f => (long)f.Triangles)} without");
    }

    private static void Same(List<(byte[] Pixels, int Triangles)> with, List<(byte[] Pixels, int Triangles)> without, string what)
    {

        for (int i = 0; i < with.Count; i++)
        {
            int different = 0;
            for (int p = 0; p < with[i].Pixels.Length; p += 4)
                if (!with[i].Pixels.AsSpan(p, 4).SequenceEqual(without[i].Pixels.AsSpan(p, 4))) different++;
            Assert.True(different == 0, $"{what}, frame {i}: {different} pixels differ");
            // Something is on screen, so that equal pictures say something
            Assert.True(without[i].Pixels.Distinct().Count() > 8, $"{what}, frame {i}: the picture is nearly blank");
        }
    }

    private static List<(byte[] Pixels, int Triangles)> Draw(Scene scene, List<View> views, Action<Renderer> set)
    {
        // A renderer of its own: no pyramid left over from the other run
        using var renderer = new Renderer(Path.Combine(AppContext.BaseDirectory, "Shaders"), Width, Height)
        {
            AdaptiveQuality = false,
            // To the last pixel: which of two triangles as near wins in software is chance, and what is loaded a matter of time
            SoftwareRaster = false, FillGeometry = true,
            LodPixelError = 0.002f,   // keeps the distant copies on clusters rather than on a whole simpler level
        };
        set(renderer);
        using var target = Framebuffer.CreateColor(Width, Height, 0, hdr: false, DepthMode.None);
        renderer.Post.FinalTarget = target;
        var camera = new Camera(views[0].From, (float)Width / Height);

        var frames = new List<(byte[], int)>();
        foreach (var view in views)
        {
            camera.Position = view.From;
            camera.LookAt(view.At);
            renderer.Render(scene, camera);
            GL.Finish();   // so that the triangle counts read back are ready by the next frame

            var pixels = new byte[Width * Height * 4];
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.Handle);
            GL.ReadPixels(0, 0, Width, Height, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
            frames.Add((pixels, renderer.TrianglesDrawn));
        }
        Assert.Equal(ErrorCode.NoError, GL.GetError());
        return frames;
    }
}
