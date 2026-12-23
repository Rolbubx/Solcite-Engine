// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>The trees that rays on the GPU walk through, and that they find there what the CPU finds.</summary>
public sealed class TriangleTreeTests
{
    static TriangleTreeTests() => Mesh.Headless = true;   // before Shapes(), which xUnit calls without a test at hand

    private static Vector3[] Soup(int triangles, int seed, Func<Random, int, Vector3> place)
    {
        var random = new Random(seed);
        var corners = new Vector3[triangles * 3];
        for (int i = 0; i < triangles; i++)
        {
            var at = place(random, i);
            for (int c = 0; c < 3; c++) corners[i * 3 + c] = at + new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
        }
        return corners;
    }

    public static IEnumerable<object[]> Shapes()
    {
        yield return new object[] { TriangleTree.Corners(Primitives.Torus()) };
        yield return new object[] { TriangleTree.Corners(Primitives.Plane()) };
        yield return new object[] { Soup(1, 1, (_, _) => Vector3.Zero) };
        yield return new object[] { Soup(2, 1, (_, _) => Vector3.Zero) };
        yield return new object[] { Soup(3000, 2, (r, _) => new Vector3(r.NextSingle(), r.NextSingle(), r.NextSingle()) * 50f) };
        // Every split takes off only a few: the tree would get far too deep if it were let
        yield return new object[] { Soup(3000, 3, (_, i) => new Vector3(MathF.Pow(1.02f, i), 0f, 0f)) };
        yield return new object[] { Enumerable.Repeat(Soup(1, 4, (_, _) => Vector3.One), 500).SelectMany(t => t).ToArray() };
    }

    [Theory, MemberData(nameof(Shapes))]
    public void EveryTriangle_IsInOneLeaf_WithinAllItsBoxes(Vector3[] corners)
    {
        var tree = TriangleTree.Build(corners)!;
        Assert.True(TriangleTree.IsSound(tree.Nodes, tree.Triangles.Length, TriangleTree.MaxDepth));
        Assert.Equal(corners.Length / 3, tree.Triangles.Length);
        var seen = new int[tree.Triangles.Length];
        Walk(0, tree.Bounds);
        Assert.All(seen, n => Assert.Equal(1, n));

        void Walk(int index, Aabb around)
        {
            var node = tree.Nodes[index];
            Enter(node.Left, new Aabb(node.LeftMin, node.LeftMax), around);
            if (node.RightMin.X < 1e29f) Enter(node.Right, new Aabb(node.RightMin, node.RightMax), around);
        }

        void Enter(int link, Aabb box, Aabb around)
        {
            Assert.True(around.Contains(box.Min) && around.Contains(box.Max));
            if (link >= 0)
            {
                Walk(link, box);
                return;
            }
            var (first, count) = TriangleTree.LeafOf(link);
            var loose = new Aabb(box.Min - new Vector3(1e-3f), box.Max + new Vector3(1e-3f));
            for (int i = first; i < first + count; i++)
            {
                seen[i]++;
                var t = tree.Triangles[i];
                Assert.True(loose.Contains(t.A) && loose.Contains(t.A + t.AB) && loose.Contains(t.A + t.AC));
            }
        }
    }

    [Fact]
    public void TrianglesWithoutASurface_AreLeftOut()
    {
        var corners = Soup(3, 5, (_, _) => Vector3.Zero);
        corners[1] = corners[2] = corners[0];
        corners[4].X = float.NaN;
        Assert.Single(TriangleTree.Build(corners)!.Triangles);
        Assert.Null(TriangleTree.Build(new Vector3[3]));
    }

    [Fact]
    public void ATree_IsKeptOnDisk_AndADamagedFileIsNotUsed()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var mesh = Primitives.Torus(1f, 0.3f, 80, 40);
            TriangleTree Take(out int built)
            {
                using var store = new TriangleTreeStore(folder);
                Assert.True(store.Take(mesh, mesh.GeometryKey, wait: true, out var tree));
                built = store.Built;
                return tree!;
            }
            var first = Take(out int once);
            var again = Take(out int twice);
            Assert.Equal((1, 0), (once, twice));
            Assert.Equal(first.Nodes, again.Nodes);
            Assert.Equal(first.Triangles, again.Triangles);
            Assert.Equal(first.Bounds, again.Bounds);

            string file = Assert.Single(Directory.GetFiles(folder));
            var bytes = File.ReadAllBytes(file);
            BitConverter.GetBytes(0).CopyTo(bytes, 16);   // the first node leads back to itself
            File.WriteAllBytes(file, bytes);
            Assert.Null(TriangleTree.TryLoad(file, mesh));
            File.WriteAllBytes(file, bytes[..^5]);
            Assert.Null(TriangleTree.TryLoad(file, mesh));
            Take(out int repaired);
            Assert.Equal(1, repaired);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, SaailMode.Advanced, 1)]
    [InlineData(true, SaailMode.Standard, 0)]
    [InlineData(false, SaailMode.Advanced, 0)]
    public void AGame_ShipsTheTreesOfItsBigMeshes_IfItUsesAsail(bool saail, SaailMode mode, int expected)
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string? found = null;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
            var paths = ProjectPaths.Open(folder, out _)!;
            var scene = new Scene { Simulate = false };
            scene.Volume.Set("Saail", "Enabled", saail);
            scene.Volume.Set("Saail", "Mode", mode);
            var big = Primitives.Torus(1f, 0.31f, 81, 41);
            scene.Add(new GameObject(big, Vector3.Zero));
            scene.Add(new GameObject(Primitives.Torus(1f, 0.31f, 81, 41), Vector3.One) { Visible = false });
            scene.Add(new GameObject(Primitives.Cube(1f), Vector3.One));   // built faster than read
            scene.Add(new Terrain(10f, 10f, 80));                          // a game makes its mesh anew

            var assets = new AssetShipper(Path.Combine(folder, "out"), paths, new List<string>());
            Assert.Equal(expected, TriangleTreeExporter.Write(new[] { scene }, assets, cache: null));
            if (expected == 0) return;

            // Where the game would look for it
            string file = Assert.Single(Directory.GetFiles(Path.Combine(folder, "out", TriangleTreeStore.GameFolder)));
            found = ModelCache.ResolvePath($"{AssetPack.Prefix}{TriangleTreeStore.GameFolder}/{Path.GetFileName(file)}");
            Directory.CreateDirectory(Path.GetDirectoryName(found)!);
            File.Copy(file, found, overwrite: true);
            using var store = new TriangleTreeStore(cache: null);
            Assert.True(store.Take(Primitives.Torus(1f, 0.31f, 81, 41), big.GeometryKey, wait: true, out var tree));
            Assert.Equal(0, store.Built);
            Assert.Equal(TriangleTree.Build(big)!.Nodes, tree!.Nodes);
            Assert.Equal(TriangleTree.Build(big)!.Triangles, tree.Triangles);
        }
        finally
        {
            if (found != null) File.Delete(found);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ATree_KeepsPlacesOnTheTexture_AndColors()
    {
        var plane = Primitives.Plane(4f, 4f, 40);
        Assert.Empty(TriangleTree.Build(plane)!.Colors);   // all white: nothing to keep

        // The colour and the place on the texture follow from where a vertex is, so each triangle can be checked wherever it went
        var vertices = plane.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++)
        {
            float x = vertices[i].Position.X / 4f + 0.5f, z = vertices[i].Position.Z / 4f + 0.5f;
            vertices[i].Color = new Vector4(x, z, 0.25f, 1f);
            vertices[i].UV = new Vector2(x + 100f, -z);   // far off: whole repeats may go
        }
        var painted = new Mesh(vertices, plane.Indices);
        var tree = TriangleTree.Build(painted)!;
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.tree");
        try
        {
            tree.Save(file);
            var read = TriangleTree.TryLoad(file, painted)!;
            Assert.Null(TriangleTree.TryLoad(file, Primitives.Cube()));   // another mesh
            Assert.Equal(tree.Colors, read.Colors);
            Assert.Equal(tree.Triangles, read.Triangles);
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Equal(tree.Triangles.Length, tree.Colors.Length);
        for (int i = 0; i < tree.Triangles.Length; i++)
        {
            var t = tree.Triangles[i];
            var middle = t.A + (t.AB + t.AC) / 3f;
            Assert.Equal(middle.X / 4f + 0.5f, Channel(tree.Colors[i], 0), 0.01f);
            Assert.Equal(middle.Z / 4f + 0.5f, Channel(tree.Colors[i], 8), 0.01f);
            Assert.Equal(0.25f, Channel(tree.Colors[i], 16), 0.01f);
            Near(t.A, t.UvA);
            Near(t.A + t.AB, t.UvB);
            Near(t.A + t.AC, t.UvC);
        }

        static float Channel(uint color, int shift) => MathF.Pow((color >> shift & 255) / 255f, 2f);

        static void Near(Vector3 corner, uint uv)
        {
            Assert.Equal(corner.X / 4f + 0.5f, (float)BitConverter.UInt16BitsToHalf((ushort)uv), 0.002f);
            Assert.Equal(-(corner.Z / 4f + 0.5f), (float)BitConverter.UInt16BitsToHalf((ushort)(uv >> 16)), 0.002f);
        }
    }

    private const string LookShader = """
        layout(local_size_x = 1) in;
        #include "triangles.glsl"
        #include "triangle_looks.glsl"
        layout(std430, binding = 1) buffer Rays { vec4 rays[]; };   // from, d; then the colour and the glow found
        void main()
        {
            uint i = gl_GlobalInvocationID.x * 2u;
            TreeHit hit = traceTriangles(rays[i].xyz, rays[i + 1u].xyz, 1e6, rays[i].w > 0.5);
            vec3 color = vec3(-1.0), glow = vec3(-1.0);
            bool known = hit.t >= 0.0 && lookOf(hit, 0.01, color, glow);
            rays[i] = vec4(color, known ? 1.0 : 0.0);
            rays[i + 1u] = vec4(glow, hit.t);
        }
        """;

    [GlFact]
    public void ARay_FindsTheColorOfWhatItMeets()
    {
        GLFWProvider.CheckForMainThread = false;
        using var window = new NativeWindow(new NativeWindowSettings
        {
            StartVisible = false, ClientSize = new Vector2i(16, 16), APIVersion = new Version(4, 3),
            Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
        });
        window.MakeCurrent();
        string shaders = Path.Combine(AppContext.BaseDirectory, "Shaders"), file = Path.Combine(shaders, $"test_{Guid.NewGuid():N}.comp");
        File.WriteAllText(file, LookShader);
        using var shader = Shader.Compute(file);
        File.Delete(file);
        using var scene = new TriangleScene(cache: null, shaders);

        // Left half red, right half blue, over a floor turned a quarter; a plain one, one that glows, one that is not lit
        var pixels = new byte[256 * 64 * 4];
        for (int i = 0; i < 256 * 64; i++) (pixels[i * 4 + (i % 256 < 128 ? 0 : 2)], pixels[i * 4 + 3]) = (255, 255);
        using var halves = Texture.FromPixels(pixels, 256, 64);
        var painted = new GameObject(Primitives.Plane(4f, 4f), Vector3.Zero) { EulerAngles = new Vector3(0f, 90f, 0f), Scale = new Vector3(2f, 1f, 1f) };
        painted.Material.DiffuseMap = halves;
        var plain = new GameObject(Primitives.Plane(4f, 4f), new Vector3(20f, 0f, 0f));
        plain.Material.Color = new Color4(1f, 0f, 1f, 1f);
        var glowing = new GameObject(Primitives.Plane(4f, 4f), new Vector3(40f, 0f, 0f));
        (glowing.Material.Emissive, glowing.Material.EmissiveIntensity, glowing.Material.EmissiveMap) = (Color4.White, 3f, halves);
        var unlit = new GameObject(Primitives.Plane(4f, 4f), new Vector3(60f, 0f, 0f));
        (unlit.Material.Unlit, unlit.Material.Color) = (true, new Color4(0f, 1f, 0f, 1f));
        var ghost = new GameObject(Primitives.Plane(4f, 4f), new Vector3(80f, 0f, 0f)) { CastShadow = false };
        var objects = new List<GameObject> { painted, plain, glowing, unlit, ghost };

        // Along its x axis, which is -z of the world now
        var found = Look((0f, 2f, false), (0f, -2f, false), (20f, 0f, false), (39f, 0f, false), (41f, 0f, false), (60f, 0f, false), (80f, 0f, false), (80f, 0f, true), (20f, 0f, true));
        Assert.Equal(new[] { Vector3.UnitX, Vector3.UnitZ, new Vector3(1f, 0f, 1f) }, found.Take(3).Select(f => Rounded(f.Color)));
        Assert.Equal(new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.UnitX * 3f, Vector3.UnitZ * 3f, Vector3.UnitY }, found.Take(6).Select(f => Rounded(f.Glow)));
        Assert.Equal(Vector3.Zero, Rounded(found[5].Color));
        Assert.All(found, f => Assert.Equal(f != found[7], f.Hit));   // no shadow, but there to be seen

        // Another colour, without anything having moved
        plain.Material.Color = new Color4(0f, 1f, 0f, 1f);
        Assert.Equal(Vector3.UnitY, Rounded(Look((20f, 0f, false))[0].Color));
        // More textures than there is room for: those not used any more make room
        for (int round = 0; round < 2; round++)
        {
            var many = Enumerable.Range(0, 200).Select(_ => Texture.FromPixels(new byte[] { 0, 0, 255, 255 }, 1, 1)).ToList();
            foreach (var texture in many)
            {
                var one = new GameObject(plain.Model, new Vector3(0f, -50f, 0f));
                one.Material.DiffuseMap = texture;
                objects.Add(one);
            }
            Assert.Equal(Vector3.UnitX, Rounded(Look((0f, 2f, false))[0].Color));
            objects.RemoveRange(5, 200);
            foreach (var texture in many) texture.Dispose();
        }
        Assert.Equal(ErrorCode.NoError, GL.GetError());

        static Vector3 Rounded(Vector3 v) => new(MathF.Round(v.X, 1), MathF.Round(v.Y, 1), MathF.Round(v.Z, 1));

        List<(Vector3 Color, Vector3 Glow, bool Hit)> Look(params (float X, float Z, bool Any)[] at)
        {
            scene.Update(objects, wait: true);
            var rays = at.SelectMany(a => new[] { new Vector4(a.X, 5f, a.Z, a.Any ? 1f : 0f), new Vector4(0f, -1f, 0f, 0f) }).ToArray();
            int buffer = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, rays.Length * 16, rays, BufferUsageHint.StaticRead);
            shader.Use();
            scene.Bind(shader);
            scene.BindLooks(shader, 3);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, buffer);
            GL.DispatchCompute(at.Length, 1, 1);
            GL.MemoryBarrier(MemoryBarrierFlags.BufferUpdateBarrierBit);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
            GL.GetBufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, rays.Length * 16, rays);
            GL.DeleteBuffer(buffer);
            return rays.Chunk(2).Select(r => (r[0].Xyz, r[1].Xyz, r[1].W >= 0f)).ToList();
        }
    }

    private const string RayShader = """
        layout(local_size_x = 64) in;
        #include "triangles.glsl"
        struct Ray { vec4 from, d; };
        layout(std430, binding = 0) readonly buffer Rays { Ray rays[]; };
        layout(std430, binding = 1) writeonly buffer Found { vec4 found[]; };
        uniform bool uAny;
        void main()
        {
            uint i = gl_GlobalInvocationID.x;
            if (i >= uint(rays.length())) return;
            TreeHit hit = traceTriangles(rays[i].from.xyz, rays[i].d.xyz, rays[i].from.w, uAny);
            found[i] = vec4(hit.normal, hit.t);
        }
        """;

    [GlFact]
    public void TheGpuFindsTheTrianglesTheCpuFinds()
    {
        GLFWProvider.CheckForMainThread = false;
        using var window = new NativeWindow(new NativeWindowSettings
        {
            StartVisible = false, ClientSize = new Vector2i(16, 16), APIVersion = new Version(4, 3),
            Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
        });
        window.MakeCurrent();
        string shaders = Path.Combine(AppContext.BaseDirectory, "Shaders"), file = Path.Combine(shaders, $"test_{Guid.NewGuid():N}.comp");
        File.WriteAllText(file, RayShader);
        using var shader = Shader.Compute(file);
        File.Delete(file);
        using var scene = new TriangleScene(cache: null);

        var random = new Random(7);
        float Next(float size) => (random.NextSingle() - 0.5f) * size;
        var objects = new List<GameObject> { new(Primitives.Plane(40f, 40f, 3), new Vector3(0f, -6f, 0f)) };
        for (int i = 0; i < 60; i++)
            objects.Add(new GameObject(i % 3 == 0 ? Primitives.Torus() : i % 3 == 1 ? Primitives.Sphere() : Primitives.Cube(),
                new Vector3(Next(20f), Next(10f), Next(20f)))
            {
                // Also stretched and mirrored ones
                Scale = new Vector3(0.3f + random.NextSingle() * 3f, 0.3f + random.NextSingle(), i % 5 == 0 ? -1f : 1f),
                EulerAngles = new Vector3(Next(360f), Next(360f), Next(360f)),
            });
        var land = new Terrain(40f, 40f, 32, baseHeight: -7f);
        objects.Add(land.Object);
        Check();

        // Something moved, went, and was reshaped
        objects[5].Position += new Vector3(2f, 1f, 0f);
        objects.RemoveAt(9);
        land.Sculpt(TerrainBrush.Raise, new Vector3(3f, 0f, 3f), 8f, 5f, 1f);
        land.Apply();
        Check();
        objects.Clear();
        Check(expectHits: false);

        void Check(bool expectHits = true)
        {
            scene.Update(objects, wait: true);
            Assert.Equal(0, scene.Pending);
            Assert.Equal(objects.Count, scene.InstanceCount);
            const int count = 20_000;
            var rays = new Vector4[count * 2];
            for (int i = 0; i < count; i++)
            {
                var d = new Vector3(Next(2f), Next(2f), Next(2f));
                if (i % 50 == 0) d = new Vector3(0f, i % 100 == 0 ? -1f : 1f, 0f);   // along an axis
                rays[i * 2] = new Vector4(Next(24f), Next(14f), Next(24f), i % 4 == 0 ? 5f : 1e6f);
                rays[i * 2 + 1] = new Vector4(d, 0f);
            }
            var trees = objects.Select(o => (Tree: TriangleBvh.FromTriangles(TriangleTree.Corners(o.Model.Parts[0].Mesh)),
                ToLocal: Matrix4.Invert(o.Transform.WorldMatrix))).ToList();
            var closest = Trace(rays, any: false);
            var some = Trace(rays, any: true);
            int hits = 0, off = 0;
            for (int i = 0; i < count; i++)
            {
                Vector3 from = rays[i * 2].Xyz, d = rays[i * 2 + 1].Xyz;
                float expected = rays[i * 2].W;
                bool hit = false;
                foreach (var (tree, toLocal) in trees)
                    if (tree.Raycast(Vector3.TransformPosition(from, toLocal), Vector3.TransformVector(d, toLocal), out float t) && t < expected)
                        (expected, hit) = (t, true);
                if (hit) hits++;
                if (hit != closest[i].W >= 0f || (hit && MathF.Abs(closest[i].W - expected) > 1e-3f * (1f + expected))) off++;
                Assert.Equal(closest[i].W >= 0f, some[i].W >= 0f);
                if (closest[i].W < 0f) continue;
                Assert.True(some[i].W >= closest[i].W);
                Assert.Equal(1f, closest[i].Xyz.Length, 3);
                Assert.True(Vector3.Dot(closest[i].Xyz, d) <= 1e-4f);
            }
            Assert.InRange(off, 0, count / 2000);   // a ray along an edge may go either way
            if (expectHits) Assert.InRange(hits, count / 4, count - 1);
            else Assert.Equal(0, hits);
        }

        Vector4[] Trace(Vector4[] rays, bool any)
        {
            int from = GL.GenBuffer(), to = GL.GenBuffer();
            var found = new Vector4[rays.Length / 2];
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, from);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, rays.Length * 16, rays, BufferUsageHint.StaticDraw);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, to);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, found.Length * 16, found, BufferUsageHint.StaticRead);
            shader.Use();
            shader.SetBool("uAny", any);
            scene.Bind(shader);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, from);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, to);
            GL.DispatchCompute((found.Length + 63) / 64, 1, 1);
            GL.MemoryBarrier(MemoryBarrierFlags.BufferUpdateBarrierBit);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, to);
            GL.GetBufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, found.Length * 16, found);
            Assert.Equal(ErrorCode.NoError, GL.GetError());
            GL.DeleteBuffer(from);
            GL.DeleteBuffer(to);
            return found;
        }
    }

    [Fact]
    public void WhatIsSentToTheGpu_HasTheSizeTheShaderExpects()
    {
        Assert.Equal(TriangleTree.NodeSize, Marshal.SizeOf<TriangleTree.Node>());
        Assert.Equal(TriangleTree.TriangleSize, Marshal.SizeOf<TriangleTree.Triangle>());
        string glsl = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Shaders", "triangles.glsl"));
        int stack = int.Parse(System.Text.RegularExpressions.Regex.Match(glsl, @"TREE_STACK (\d+)").Groups[1].Value);
        Assert.True(stack >= TriangleTree.MaxDepth + TriangleScene.MaxTopDepth + 2);
    }
}
