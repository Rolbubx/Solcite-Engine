// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

/// <summary>Streaming clusters, without a graphics card: whatever is loaded, the surface is whole.</summary>
public class ClusterStreamingTests
{
    public ClusterStreamingTests() => Mesh.Headless = true;

    private static Mesh Torus()
    {
        var mesh = ClusterLodTests.Torus();
        mesh.GenerateLods();
        return mesh;
    }

    [Theory]
    [InlineData(5f, 0f, 0f, 0.001f)]
    [InlineData(5f, 1f, 0f, 0.01f)]
    [InlineData(12f, 3f, 7f, 0.002f)]
    public void EveryCutIsClosedWhateverIsLoaded(float x, float y, float z, float allowed)
    {
        var lod = Torus().Clusters!;
        var (groups, _) = StreamedMesh.GroupsOf(lod);
        var random = new Random(4);
        var sizes = new HashSet<int>();
        foreach (double share in new[] { 0.0, 0.1, 0.4, 0.8, 0.95, 1.0 })
        {
            // Coarse first, each only when all it rests on are there
            var loaded = new bool[groups.Length];
            for (int g = groups.Length - 1; g >= 0; g--)
                loaded[g] = groups[g].Root || random.NextDouble() < share && groups[g].Parents.All(p => loaded[p]);

            var picked = new List<int>();
            lod.Select(new Vector3(x, y, z), allowed, picked, g => loaded[g]);
            var edges = new Dictionary<(uint, uint), int>();
            foreach (var c in picked.Select(i => lod.Clusters[i]))
                for (int t = c.First; t < c.First + c.Count; t += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        uint a = lod.Indices[t + k], b = lod.Indices[t + (k + 1) % 3];
                        var edge = (Math.Min(a, b), Math.Max(a, b));
                        edges[edge] = edges.GetValueOrDefault(edge) + 1;
                    }
            Assert.NotEmpty(edges);
            Assert.All(edges.Values, uses => Assert.Equal(2, uses));
            sizes.Add(edges.Count);
            if (share == 1.0)
            {
                var all = new List<int>();
                lod.Select(new Vector3(x, y, z), allowed, all);
                Assert.Equal(all, picked);
            }
        }
        Assert.True(sizes.Count > 2);
    }

    [Fact]
    public void AGroupRestsOnCoarserOnesOnlyAndRootsOnNothing()
    {
        var (groups, _) = StreamedMesh.GroupsOf(Torus().Clusters!);
        Assert.Contains(groups, g => g.Root);
        for (int g = 0; g < groups.Length; g++)
        {
            Assert.NotEmpty(groups[g].Clusters);
            Assert.Equal(groups[g].Root, groups[g].Parents.Length == 0);
            Assert.All(groups[g].Parents, p => Assert.True(p > g));
        }
    }

    [Fact]
    public void WhatThePoolHoldsIsTheMesh()
    {
        var mesh = Torus();
        var lod = mesh.Clusters!;
        var (groups, first) = StreamedMesh.GroupsOf(lod);
        foreach (var group in groups)
        {
            var data = StreamedMesh.Build(lod, mesh.Vertices, group)!;
            Assert.Equal(0, data.Length % PackedVertex.SizeInBytes);
            var indices = MemoryMarshal.Cast<byte, ushort>(data);
            var vertices = MemoryMarshal.Cast<byte, PackedVertex>(data)[StreamedMesh.IndexUnits(group.IndexCount)..];
            foreach (int c in group.Clusters)
                for (int i = 0; i < lod.Clusters[c].Count; i++)
                {
                    var expected = mesh.Vertices[lod.Indices[lod.Clusters[c].First + i]];
                    var actual = vertices[indices[first[c] + i]];
                    Assert.Equal(expected.Position, actual.Position);
                    Assert.Equal(expected.UV, actual.UV);
                    Assert.InRange(actual.NormalY / 32767f, expected.Normal.Y - 1e-4f, expected.Normal.Y + 1e-4f);
                }
        }
    }

    [Fact]
    public void RangesNeverOverlapAndJoinAgain()
    {
        var ranges = new RangeAllocator();
        Assert.Equal(-1, ranges.Take(1));
        ranges.Grow(500);
        ranges.Grow(1000);
        var random = new Random(2);
        var taken = new List<(int First, int Count)>();
        var owner = new bool[1000];
        for (int n = 0; n < 5000; n++)
        {
            if (random.Next(2) == 0 && taken.Count > 0)
            {
                int i = random.Next(taken.Count);
                ranges.Free(taken[i].First, taken[i].Count);
                Array.Fill(owner, false, taken[i].First, taken[i].Count);
                taken.RemoveAt(i);
                continue;
            }
            int count = random.Next(1, 60), first = ranges.Take(count);
            if (first < 0) continue;
            for (int k = first; k < first + count; k++) { Assert.False(owner[k]); owner[k] = true; }
            taken.Add((first, count));
            Assert.Equal(taken.Sum(t => t.Count), ranges.Used);
        }
        foreach (var (first, count) in taken) ranges.Free(first, count);
        Assert.Equal(0, ranges.Take(1000));   // all in one piece again
    }
}
