// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

/// <summary>The cluster hierarchy: whatever the camera, the clusters picked make one surface without holes.</summary>
public class ClusterLodTests
{
    public ClusterLodTests() => Mesh.Headless = true;

    /// <summary>A bumpy closed torus: every edge of it has exactly two triangles.</summary>
    internal static Mesh Torus(int major = 320, int minor = 100)
    {
        var vertices = new Vertex[major * minor];
        var indices = new List<uint>();
        for (int i = 0; i < major; i++)
            for (int j = 0; j < minor; j++)
            {
                float u = MathF.Tau * i / major, v = MathF.Tau * j / minor;
                var out_ = new Vector3(MathF.Cos(u), 0f, MathF.Sin(u));
                var normal = out_ * MathF.Cos(v) + Vector3.UnitY * MathF.Sin(v);
                float tube = 1f + 0.03f * MathF.Sin(17f * u) * MathF.Sin(9f * v);
                vertices[i * minor + j] = new Vertex(out_ * 4f + normal * tube, normal, Vector2.Zero);

                uint a = (uint)(i * minor + j), b = (uint)((i + 1) % major * minor + j);
                uint c = (uint)((i + 1) % major * minor + (j + 1) % minor), d = (uint)(i * minor + (j + 1) % minor);
                indices.AddRange(new[] { a, b, c, a, c, d });
            }
        return new Mesh(vertices, indices.ToArray());
    }

    [Theory]
    [InlineData(5f, 0f, 0f, 0.001f)]
    [InlineData(5f, 1f, 0f, 0.01f)]
    [InlineData(12f, 3f, 7f, 0.002f)]
    [InlineData(80f, 0f, 0f, 0.002f)]
    public void EveryCutIsClosed(float x, float y, float z, float allowed)
    {
        var mesh = Torus();
        mesh.GenerateLods();
        var clusters = mesh.Clusters!;
        var picked = new List<int>();
        clusters.Select(new Vector3(x, y, z), allowed, picked);

        var edges = new Dictionary<(uint, uint), int>();
        int triangles = 0;
        foreach (var c in picked.Select(i => clusters.Clusters[i]))
            for (int t = c.First; t < c.First + c.Count; t += 3, triangles++)
                for (int k = 0; k < 3; k++)
                {
                    uint a = clusters.Indices[t + k], b = clusters.Indices[t + (k + 1) % 3];
                    var edge = (Math.Min(a, b), Math.Max(a, b));
                    edges[edge] = edges.GetValueOrDefault(edge) + 1;
                }

        Assert.InRange(triangles, 1, mesh.Indices.Length / 3);
        Assert.All(edges.Values, uses => Assert.Equal(2, uses));
    }

    /// <summary>The torus with hard edges everywhere: every triangle has its own three vertices and one normal.</summary>
    internal static Mesh FlatTorus()
    {
        var smooth = Torus();
        var vertices = smooth.Indices.Select(i => smooth.Vertices[i]).ToArray();
        for (int t = 0; t < vertices.Length; t += 3)
        {
            var normal = Vector3.Cross(vertices[t + 1].Position - vertices[t].Position, vertices[t + 2].Position - vertices[t].Position).Normalized();
            for (int k = 0; k < 3; k++) vertices[t + k] = new Vertex(vertices[t + k].Position, normal, Vector2.Zero);
        }
        return new Mesh(vertices, Enumerable.Range(0, vertices.Length).Select(i => (uint)i).ToArray());
    }

    [Theory]
    [InlineData(5f, 1f, 0f, 0.01f)]
    [InlineData(80f, 0f, 0f, 0.002f)]
    public void HardEdgesEverywhereStillSimplifyWithoutCracks(float x, float y, float z, float allowed)
    {
        var mesh = FlatTorus();
        mesh.GenerateLods();
        var clusters = mesh.Clusters!;
        var picked = new List<int>();
        clusters.Select(new Vector3(x, y, z), allowed, picked);

        // Edges by place: the vertices are all apart
        var edges = new Dictionary<(Vector3, Vector3), int>();
        int triangles = 0;
        foreach (var c in picked.Select(i => clusters.Clusters[i]))
            for (int t = c.First; t < c.First + c.Count; t += 3, triangles++)
                for (int k = 0; k < 3; k++)
                {
                    var a = mesh.Vertices[clusters.Indices[t + k]].Position;
                    var b = mesh.Vertices[clusters.Indices[t + (k + 1) % 3]].Position;
                    var edge = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
                    edges[edge] = edges.GetValueOrDefault(edge) + 1;
                }

        Assert.All(edges.Values, uses => Assert.Equal(2, uses));
        Assert.InRange(triangles, 1, mesh.Indices.Length / 3 * 3 / 4);
        Assert.True(clusters.Clusters.Where(c => float.IsPositiveInfinity(c.ParentError)).Sum(c => c.Count / 3) < 5000);
    }

    [Fact]
    public void NoTriangleThatShowsItsFrontIsLeftOutForFacingAway()
    {
        var mesh = Torus();
        mesh.GenerateLods();
        var lod = mesh.Clusters!;
        var random = new Random(5);
        float Next() => (float)random.NextDouble() * 24f - 12f;
        int away = 0, all = 0;
        for (int n = 0; n < 40; n++)
        {
            var eye = new Vector3(Next(), Next(), Next());
            foreach (var c in lod.Clusters)
            {
                all++;
                if (!ClusterLod.FacesAway(c, eye)) continue;
                away++;
                for (int t = c.First; t < c.First + c.Count; t += 3)
                {
                    Vector3 a = mesh.Vertices[lod.Indices[t]].Position, b = mesh.Vertices[lod.Indices[t + 1]].Position,
                        d = mesh.Vertices[lod.Indices[t + 2]].Position;
                    Assert.True(Vector3.Dot(Vector3.Cross(b - a, d - a), eye - a) <= 0f);
                }
            }
        }
        Assert.InRange(away, all / 10, all / 2);   // it does leave a good part out
    }

    [Fact]
    public void FurtherAwayMeansFewerTriangles()
    {
        var mesh = Torus();
        mesh.GenerateLods();
        int Triangles(float distance)
        {
            var picked = new List<int>();
            mesh.Clusters!.Select(new Vector3(distance, 0f, 0f), 0.002f, picked);
            return picked.Sum(i => mesh.Clusters.Clusters[i].Count) / 3;
        }

        Assert.True(Triangles(1000f) < Triangles(20f) && Triangles(20f) < Triangles(5f));
        Assert.True(Triangles(1000f) < mesh.Indices.Length / 3 / 20);
    }

    [Fact]
    public void OnlyTheCamerasViewLeavesOutClustersOutOfView()
    {
        var mesh = Torus();
        mesh.GenerateLods();
        var cut = new ClusterCut();
        // The camera sees the +x half; a reflection probe looks all around
        mesh.UpdateCut(cut, new Vector3(12f, 0f, 0f), 0.002f, (center, _) => center.X > 0f);

        var probe = cut.For(inViewOnly: false);
        var camera = cut.For(inViewOnly: true);
        Assert.Same(cut.All, probe);
        Assert.Same(cut.InView, camera);
        Assert.InRange(camera.Triangles, 1, probe.Triangles - 1);
    }
}
