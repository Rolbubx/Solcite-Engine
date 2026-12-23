// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.CompilerServices;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>Levels of detail kept on disk: what is read back is what was built, and nothing stale or damaged is.</summary>
public class LodCacheTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lod-cache-").FullName;

    public LodCacheTests() => Mesh.Headless = true;

    // The tests must build what they test: never from, or into, the cache of whoever runs them
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void NoUserCache() => MeshLodCache.Folder = null;
#pragma warning restore CA2255

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Big enough for clusters.</summary>
    private static Mesh Big(float radius = 0.5f) => Primitives.Sphere(radius, 256);

    private string FileOf(MeshLevels levels) => Path.Combine(_folder, MeshLodCache.FileName(levels.Key!.Value));

    private static void AssertSame(MeshLevels expected, MeshLevels actual)
    {
        Assert.Equal(expected.Lods.Length, actual.Lods.Length);
        for (int i = 0; i < expected.Lods.Length; i++)
        {
            Assert.Equal(expected.Lods[i].Error, actual.Lods[i].Error);
            Assert.Equal(expected.Lods[i].Indices, actual.Lods[i].Indices);
            Assert.Equal(expected.Lods[i].ExtraVertices, actual.Lods[i].ExtraVertices);
            Assert.Equal(expected.Lods[i].ExtraSources, actual.Lods[i].ExtraSources);
        }
        Assert.Equal(expected.Clusters?.Clusters, actual.Clusters?.Clusters);
        Assert.Equal(expected.Clusters?.Indices, actual.Clusters?.Indices);
    }

    [Fact]
    public void WhatIsReadBackIsWhatWasBuilt()
    {
        var built = Big().LoadOrBuildLevels(lockBorder: false, _folder);
        Assert.NotNull(built.Clusters);
        Assert.True(File.Exists(FileOf(built)));

        var mesh = Big();   // the same geometry, loaded again
        var read = MeshLodCache.TryLoad(FileOf(built), mesh, built.Key!.Value);
        Assert.NotNull(read);
        AssertSame(built, read);
        AssertSame(built, mesh.LoadOrBuildLevels(lockBorder: false, _folder));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void TheSecondLoadDoesNotBuild()
    {
        var built = Big().LoadOrBuildLevels(lockBorder: false, _folder);
        // A marker no build would give shows where the next answer comes from
        var marked = new MeshLevels(new[] { new MeshLod(new uint[] { 0, 1, 2 }, 123f) }, null, built.Key);
        MeshLodCache.Save(FileOf(built), built.Key!.Value, marked, Big().Vertices.Length);

        AssertSame(marked, Big().LoadOrBuildLevels(lockBorder: false, _folder));
    }

    [Fact]
    public void AnotherShapeOrAnotherWayOfBuildingHasAnotherKey()
    {
        var key = MeshLodCache.KeyOf(Big(), false, true);
        Assert.Equal(key, MeshLodCache.KeyOf(Big(), false, true));
        Assert.NotEqual(key, MeshLodCache.KeyOf(Big(0.51f), false, true));
        Assert.NotEqual(key, MeshLodCache.KeyOf(Big(), true, true));
        Assert.NotEqual(key, MeshLodCache.KeyOf(Big(), false, false));
    }

    [Fact]
    public void FoliageKeepsItsOwnVertices()
    {
        var random = new Random(1);
        float Next() => (float)random.NextDouble() * 2f - 1f;
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        for (int i = 0; i < 4096; i++)
        {
            var center = new Vector3(Next(), Next(), Next()) * 2f;
            var normal = Vector3.Normalize(new Vector3(Next(), Next(), Next()));
            var a = Vector3.Normalize(Vector3.Cross(normal, new Vector3(0.3f, 0.5f, 0.8f))) * 0.03f;
            var b = Vector3.Cross(normal, a);
            uint s = (uint)vertices.Count;
            foreach (var corner in new[] { -a - b, a - b, a + b, b - a })
                vertices.Add(new Vertex(center + corner, normal, Vector2.Zero));
            indices.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }
        var mesh = new Mesh(vertices.ToArray(), indices.ToArray());

        var built = mesh.LoadOrBuildLevels(lockBorder: true, _folder);
        Assert.Contains(built.Lods, l => l.ExtraVertices.Length > 0);
        AssertSame(built, MeshLodCache.TryLoad(FileOf(built), mesh, built.Key!.Value)!);
    }

    [Theory]
    [InlineData("cut")]
    [InlineData("longer")]
    [InlineData("index")]
    [InlineData("other")]
    public void ADamagedFileIsBuiltAgain(string damage)
    {
        var built = Big().LoadOrBuildLevels(lockBorder: false, _folder);
        string file = FileOf(built);
        var bytes = File.ReadAllBytes(file);
        switch (damage)
        {
            case "cut": Array.Resize(ref bytes, bytes.Length / 2); break;
            case "longer": Array.Resize(ref bytes, bytes.Length + 1); break;
            case "index": BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes, bytes.Length - 4); break;   // the last cluster's
            case "other": bytes[0] ^= 1; break;
        }
        File.WriteAllBytes(file, bytes);

        Assert.Null(MeshLodCache.TryLoad(file, Big(), built.Key!.Value));
        AssertSame(built, Big().LoadOrBuildLevels(lockBorder: false, _folder));
        Assert.NotNull(MeshLodCache.TryLoad(file, Big(), built.Key!.Value));   // and written again
    }

    [Fact]
    public void SmallAndEditedMeshesAreNotKept()
    {
        Assert.Null(Primitives.Sphere(0.5f, 32).LoadOrBuildLevels(false, _folder).Key);
        var edited = Big();
        edited.UpdateVertices();
        Assert.Null(edited.LoadOrBuildLevels(false, _folder).Key);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void CompileShipsTheLevelsTheGameLooksFor()
    {
        var mesh = Big();
        mesh.GenerateLods();
        var scene = new Scene { Simulate = false };
        scene.Add(new GameObject(Model.FromMesh(mesh)));
        scene.Add(new GameObject(Model.FromMesh(mesh)));   // shipped once

        File.WriteAllText(Path.Combine(_folder, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
        var assets = new AssetShipper(_folder, ProjectPaths.Open(_folder, out _)!, new List<string>());
        Assert.Equal(1, LodCacheExporter.Write(new[] { scene }, assets));

        string file = Path.Combine(_folder, MeshLodCache.GameFolder, MeshLodCache.FileName(mesh.LevelsKey!.Value));
        var read = MeshLodCache.TryLoad(file, Big(), MeshLodCache.KeyOf(Big(), false, true));
        Assert.NotNull(read);
        AssertSame(new MeshLevels(mesh.Lods.ToArray(), mesh.Clusters, null), read);
    }
}
