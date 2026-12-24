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

    // ---- the depth prepass: laying the depth first changes nothing either ----

    /// <summary>Holes with soft edges, as a leaf texture has: see-through, half and whole pixels.</summary>
    private static Texture Holes()
    {
        const int size = 128;
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float wave = MathF.Sin(x * MathF.Tau * 2f / size) * MathF.Sin(y * MathF.Tau * 2f / size);
                int at = (y * size + x) * 4;
                (rgba[at], rgba[at + 1], rgba[at + 2]) = ((byte)(60 + x), (byte)(120 + y / 2), 60);
                rgba[at + 3] = (byte)Math.Clamp((wave + 0.35f) * 400f, 0f, 255f);
            }
        return Texture.FromPixels(rgba, size, size);
    }

    /// <summary>A bush of loose cards turned every way.</summary>
    private static Mesh Cards(int seed)
    {
        var random = new Random(seed);
        float Next() => (float)random.NextDouble() * 2f - 1f;
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        for (int i = 0; i < 150; i++)
        {
            var center = new Vector3(Next(), Next(), Next()) * 1.5f;
            var turn = Quaternion.FromEulerAngles(Next() * 3f, Next() * 3f, Next() * 3f);
            uint first = (uint)vertices.Count;
            for (int c = 0; c < 4; c++)
            {
                var uv = new Vector2(c & 1, c >> 1);
                vertices.Add(new Vertex
                {
                    Position = center + turn * new Vector3(uv.X - 0.5f, uv.Y - 0.5f, 0f), Normal = turn * Vector3.UnitZ, UV = uv, Color = Vector4.One,
                });
            }
            indices.AddRange(new[] { first, first + 1, first + 3, first, first + 3, first + 2 });
        }
        return new Mesh(vertices.ToArray(), indices.ToArray(), generateTangents: true);
    }

    /// <summary>
    /// Everything the prepass must take: copies of cards, a big mesh in clusters with holes and one without, a skinned bush, a
    /// mirrored copy, and next to them what it leaves alone (a custom shader, a transparent object).
    /// </summary>
    private static Scene Leafy()
    {
        var scene = Lit();
        var holes = Holes();
        var cards = Cards(1);
        GameObject Put(Mesh mesh, Vector3 at, bool cut)
        {
            var obj = new GameObject(Model.FromMesh(mesh), at);
            if (cut) (obj.Material.DiffuseMap, obj.CullFace) = (holes, false);
            scene.Add(obj);
            return obj;
        }
        for (int i = 0; i < 12; i++) Put(cards, new Vector3(i % 4 * 2.2f - 3.3f, 1f, i / 4 * -2.4f + 3f), true).RotateY(i * 37f);
        Put(cards, new Vector3(4f, 3f, 1f), true).Scale = new Vector3(-1f, 1.2f, 0.8f);
        Put(cards, new Vector3(-4f, 3f, 1f), true).Wireframe = true;
        // Clear of the rest: where it crossed something, which of two surfaces wins a tie would differ
        var custom = Put(cards, new Vector3(3f, 1.5f, 6.8f), true);
        custom.Scale = new Vector3(0.5f);
        custom.SetShader("Pulse");

        var plain = ClusterLodTests.Torus();
        var vertices = plain.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++) vertices[i].UV = new Vector2(vertices[i].Position.X, vertices[i].Position.Z) * 0.8f;
        var big = new Mesh(vertices, plain.Indices);
        big.GenerateLods();
        Assert.NotNull(big.Clusters);
        Put(big, new Vector3(0f, 1.5f, -6f), true).RotateX(70f);
        Put(big, new Vector3(-3f, 2.5f, -9f), true).RotateX(50f);
        Put(big, new Vector3(4f, 0f, -4f), false).Scale = new Vector3(0.7f);
        Put(big, new Vector3(7f, 3f, -12f), false).RotateX(90f);

        var skinned = Cards(2);
        var bones = new Skeleton(new[] { "root" }, new[] { -1 }, new[] { Matrix4.Identity });
        skinned.SetSkin(new MeshSkin(skinned.Vertices.Select(_ => new VertexSkin { Weights = Vector4.UnitX }).ToArray(),
            new[] { 0 }, new[] { Matrix4.CreateRotationY(0.4f) * Matrix4.CreateTranslation(0.1f, 0.2f, 0.3f) }));
        var bush = Model.FromMesh(skinned);
        bush.Skeleton = bones;
        var moving = new GameObject(bush, new Vector3(-1.5f, 3f, 3f)) { CullFace = false };
        moving.Material.DiffuseMap = holes;
        scene.Add(moving);

        var glass = Put(Primitives.Cube(1f), new Vector3(0.5f, 1f, 6f), false);
        glass.SetColor(0.3f, 0.5f, 1f, 0.4f);
        scene.Add(new GameObject(Primitives.Cube(1f), new Vector3(0f, -1f, 0f)) { Scale = new Vector3(40f, 0.2f, 40f) });
        return scene;
    }

    private static List<View> AroundLeaves()
    {
        var views = new List<View>();
        for (int i = 0; i < 3; i++) views.Add(new(new(0f, 3f, 11f), new(0f, 1f, 0f)));   // last frame's pyramid is in use
        views.Add(new(new(6f, 4f, 9f), new(0f, 1f, 0f)));
        views.Add(new(new(-9f, 2f, -5f), new(0f, 1f, -5f)));
        return views;
    }

    [GlTheory]
    [InlineData("as is")]
    [InlineData("no instancing")]
    [InlineData("clusters on the CPU")]
    [InlineData("no occlusion")]
    [InlineData("no streaming")]
    [InlineData("every command")]
    [InlineData("few commands")]
    [InlineData("snapped vertices")]
    public void ADepthPrepassChangesNothing(string how)
    {
        WithAContext(() =>
        {
            using var scene = Leafy();
            if (how == "snapped vertices") scene.Volume.AddScreenShader("PS1");
            void Set(Renderer r)
            {
                Assert.True(r.MsaaSamples > 1);
                r.LodPixelError = 0.05f;
                r.Instancing = how != "no instancing";
                r.GpuClusters = how != "clusters on the CPU";
                r.ClusterOcclusion = r.OcclusionCulling = how != "no occlusion";
                r.GeometryStreaming = how != "no streaming";
                if (how == "every command") r.Clusters!.ForceAllCommands = true;
                if (how == "few commands") r.Clusters!.MostCommands = 1;
            }
            var with = Draw(scene, AroundLeaves(), r => { Set(r); r.DepthPrepass = DepthPrepassMode.On; }, r => Assert.True(r.DepthPrepassUsed));
            var without = Draw(scene, AroundLeaves(), r => { Set(r); (r.DepthPrepass, r.LastOfEqualsShows) = (DepthPrepassMode.Off, true); }, r => Assert.False(r.DepthPrepassUsed));
            SoftwareRasterizerTests.Save(with[2].Pixels, "depth prepass " + how);
            SoftwareRasterizerTests.Save(without[2].Pixels, "without prepass " + how);
            Same(with, without, "depth prepass, " + how);
            Assert.Equal(without.Select(f => f.Triangles), with.Select(f => f.Triangles));
        });
    }

    [GlFact]
    public void ADepthPrepassAndTheSoftwareRasterizerDrawTogether()
    {
        WithAContext(() =>
        {
            using var scene = Leafy();
            int software = 0;
            List<(byte[] Pixels, int Triangles)> Frames(DepthPrepassMode mode) => Draw(scene, AroundLeaves(),
                r => (r.SoftwareRaster, r.SoftwareTrianglePixels, r.LodPixelError, r.DepthPrepass) = (true, 16f, 0.05f, mode),
                r => software = Math.Max(software, r.TrianglesInSoftware));
            var with = Frames(DepthPrepassMode.On);
            Assert.True(software > 1000, $"{software} triangles in software");
            var without = Frames(DepthPrepassMode.Off);
            for (int i = 0; i < with.Count; i++)
            {
                int different = 0;
                for (int p = 0; p < with[i].Pixels.Length; p += 4)
                    if (!with[i].Pixels.AsSpan(p, 4).SequenceEqual(without[i].Pixels.AsSpan(p, 4))) different++;
                Assert.InRange(different, 0, 20);   // which of two triangles as near wins in software is chance
            }
        });
    }

    [GlFact]
    public void ADepthPrepassStartsByItselfAmongLeaves()
    {
        WithAContext(() =>
        {
            var close = new List<View> { new(new(0f, 3f, 11f), new(0f, 1f, 0f)) };
            using (var scene = Leafy())
            {
                Draw(scene, close, _ => { }, r => Assert.True(r.DepthPrepassUsed, $"cover {r.CutoutCover}"));
                Draw(scene, close, r => r.DepthPrepassCover = 1000f, r => Assert.False(r.DepthPrepassUsed));
                Draw(scene, close, r => r.View = DebugView.Wireframe, r => Assert.False(r.DepthPrepassUsed));
            }
            using (var scene = BehindAWall())
                Draw(scene, close, _ => { }, r => Assert.True(!r.DepthPrepassUsed && r.CutoutCover == 0f));
        });
    }

    [Fact]
    public void ABoxCoversItsShareOfThePicture()
    {
        var view = Matrix4.LookAt(new Vector3(0f, 0f, 10f), Vector3.Zero, Vector3.UnitY) *
                   Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1f, 0.1f, 100f);
        // The view is 20 units wide where the flat box stands
        Assert.Equal(0.25f, new Aabb(new(-5f, -5f, 0f), new(5f, 5f, 0f)).ScreenCover(view), 3);
        Assert.Equal(0.5f, new Aabb(new(0f, -50f, 0f), new(50f, 50f, 0f)).ScreenCover(view), 3);   // cut off at the edges
        Assert.Equal(0f, new Aabb(new(50f, 0f, 0f), new(60f, 5f, 0f)).ScreenCover(view), 3);
        Assert.Equal(1f, new Aabb(new(-1f), new(1f, 1f, 20f)).ScreenCover(view));                  // reaches behind the camera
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

    internal static void Same(List<(byte[] Pixels, int Triangles)> with, List<(byte[] Pixels, int Triangles)> without, string what)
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

    internal static List<(byte[] Pixels, int Triangles)> Draw(Scene scene, List<View> views, Action<Renderer> set,
        Action<Renderer>? check = null)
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
            check?.Invoke(renderer);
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
