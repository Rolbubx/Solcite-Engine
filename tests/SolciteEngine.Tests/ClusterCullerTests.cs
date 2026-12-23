// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

/// <summary>
/// A test that needs an OpenGL 4.3 context: skipped unless <c>SOLCITE_GL_TESTS=1</c>. Without a screen:
/// <c>SOLCITE_GL_TESTS=1 xvfb-run -a dotnet test tests/SolciteEngine.Tests --filter ClusterCuller</c>.
/// </summary>
public sealed class GlFactAttribute : FactAttribute
{
    public GlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SOLCITE_GL_TESTS") != "1") Skip = "Needs OpenGL 4.3: set SOLCITE_GL_TESTS=1.";
    }
}

/// <summary>The clusters picked on the GPU are those the CPU would pick.</summary>
public class ClusterCullerTests
{
    public ClusterCullerTests() => Mesh.Headless = true;   // only the clusters go to the GPU here

    private static readonly Matrix4 Placed =
        Matrix4.CreateScale(1.5f, 0.7f, 1.1f) * Matrix4.CreateRotationX(0.6f) * Matrix4.CreateTranslation(3f, -1f, 2f);

    [Fact]
    public void AViewKeepsInMeshSpaceWhatItKeepsInTheWorld()
    {
        var view = Matrix4.LookAt(new Vector3(8f, 4f, 9f), Vector3.Zero, Vector3.UnitY) *
                   Matrix4.CreatePerspectiveFieldOfView(1f, 1.6f, 0.1f, 100f);
        Assert.True(ClusterCuller.Describe(Placed, view, Vector3.Zero, 0.01f, frustum: true, out var instance));
        var planes = new[] { instance.Plane0, instance.Plane1, instance.Plane2, instance.Plane3, instance.Plane4, instance.Plane5 };

        var random = new Random(3);
        float Next() => (float)random.NextDouble() * 40f - 20f;
        int inside = 0;
        for (int i = 0; i < 2000; i++)
        {
            var local = new Vector3(Next(), Next(), Next());
            var clip = Vector4.TransformRow(new Vector4(Vector3.TransformPosition(local, Placed), 1f), view);
            bool seen = MathF.Abs(clip.X) <= clip.W && MathF.Abs(clip.Y) <= clip.W && MathF.Abs(clip.Z) <= clip.W;
            Assert.Equal(seen, planes.All(p => Vector3.Dot(p.Xyz, local) + p.W >= 0f));
            if (seen) inside++;
        }
        Assert.InRange(inside, 1, 1999);
    }

    [Fact]
    public void AFlatCopyHasNoEyeOfItsOwn() =>
        Assert.False(ClusterCuller.Describe(Matrix4.CreateScale(1f, 0f, 1f), Matrix4.Identity, Vector3.One, 0.01f, true, out _));

    [GlFact]
    public void TheGpuPicksTheClustersTheCpuPicks()
    {
        GLFWProvider.CheckForMainThread = false;
        using var window = new NativeWindow(new NativeWindowSettings
        {
            StartVisible = false, ClientSize = new Vector2i(16, 16), APIVersion = new Version(4, 3),
            Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
        });
        window.MakeCurrent();

        var mesh = ClusterLodTests.Torus();
        mesh.GenerateLods();
        var lod = mesh.Clusters!;
        int buffer = ClusterCuller.Upload(lod, first: 1000);
        using var culler = new ClusterCuller(Path.Combine(AppContext.BaseDirectory, "Shaders"));

        var view = Matrix4.LookAt(new Vector3(12f, 3f, 7f), new Vector3(5f, -1f, 2f), Vector3.UnitY) *
                   Matrix4.CreatePerspectiveFieldOfView(0.7f, 1f, 0.1f, 200f);
        var picked = new List<int>();
        foreach (bool allCommands in new[] { false, true })
            foreach (var (eye, allowed) in new[]
                     { (new Vector3(5f, 0f, 0f), 0.001f), (new Vector3(5f, 1f, 0f), 0.01f), (new Vector3(12f, 3f, 7f), 0.002f), (new Vector3(80f, 0f, 0f), 0.002f) })
            {
                culler.ForceAllCommands = allCommands;
                picked.Clear();
                lod.Select(Vector3.TransformPosition(eye, Matrix4.Invert(Placed)), allowed, picked);

                Assert.True(ClusterCuller.Describe(Placed, view, eye, allowed, frustum: false, out var everywhere));
                var all = culler.Select(lod, buffer, everywhere);
                Assert.Equal(Ranges(lod, picked), all.Select(r => r.First).Order());

                Assert.True(ClusterCuller.Describe(Placed, view, eye, allowed, frustum: true, out var seen));
                var planes = new[] { seen.Plane0, seen.Plane1, seen.Plane2, seen.Plane3, seen.Plane4, seen.Plane5 };
                // Borderline spheres may round either way
                float Reach(int i) => planes.Min(p => Vector3.Dot(p.Xyz, lod.Clusters[i].BoundsCenter) + p.W + lod.Clusters[i].BoundsRadius);
                var inView = culler.Select(lod, buffer, seen).Select(r => r.First).ToHashSet();
                Assert.Subset(Ranges(lod, picked).ToHashSet(), inView);
                Assert.Subset(inView, Ranges(lod, picked.Where(i => Reach(i) > 1e-3f)).ToHashSet());
                Assert.Empty(inView.Intersect(Ranges(lod, picked.Where(i => Reach(i) < -1e-3f))));
            }

        // Facing away: the GPU leaves out what the CPU does, and only while back faces are not drawn
        var from = new Vector3(12f, 3f, 7f);
        var eyeInMesh = Vector3.TransformPosition(from, Matrix4.Invert(Placed));
        picked.Clear();
        lod.Select(eyeInMesh, 0.002f, picked);
        culler.ForceAllCommands = false;
        culler.ConeCulling = true;
        Assert.True(ClusterCuller.Describe(Placed, view, from, 0.002f, frustum: false, out var facing));
        GL.Enable(EnableCap.CullFace);
        var fronts = culler.Select(lod, buffer, facing).Select(r => r.First).Order().ToList();
        Assert.Subset(Ranges(lod, picked).ToHashSet(), fronts.ToHashSet());
        Assert.InRange(fronts.Count, 1, picked.Count - 1);
        // Borderline cones may round either way
        float Turned(int i) => Vector3.Dot(lod.Clusters[i].BoundsCenter - eyeInMesh, lod.Clusters[i].ConeAxis)
            - lod.Clusters[i].ConeCutoff * (lod.Clusters[i].BoundsCenter - eyeInMesh).Length - lod.Clusters[i].BoundsRadius * 1.01f;
        Assert.Subset(fronts.ToHashSet(), Ranges(lod, picked.Where(i => Turned(i) < -1e-3f)).ToHashSet());
        Assert.Empty(fronts.Intersect(Ranges(lod, picked.Where(i => Turned(i) > 1e-3f))));
        GL.Disable(EnableCap.CullFace);
        Assert.Equal(Ranges(lod, picked), culler.Select(lod, buffer, facing).Select(r => r.First).Order());

        GL.DeleteBuffer(buffer);
        Assert.Equal(ErrorCode.NoError, GL.GetError());

        static List<uint> Ranges(ClusterLod lod, IEnumerable<int> clusters) =>
            clusters.Select(i => (uint)(1000 + lod.Clusters[i].First)).Order().ToList();
    }
}
