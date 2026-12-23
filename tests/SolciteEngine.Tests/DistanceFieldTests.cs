// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Editor.Export;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>The CPU side of SAAIL's distance fields: measuring meshes, keeping the results, and what has to be merged again.</summary>
public sealed class DistanceFieldTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("solcite-fields-").FullName;

    public DistanceFieldTests() => Mesh.Headless = true;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static void ForEachPoint(MeshDistanceField field, Action<Vector3, float> check)
    {
        for (int z = 0; z < field.Size.Z; z++)
            for (int y = 0; y < field.Size.Y; y++)
                for (int x = 0; x < field.Size.X; x++) check(field.PointOf(x, y, z), field[x, y, z]);
    }

    private static float ToBox(Vector3 p, Vector3 half)
    {
        var q = new Vector3(MathF.Abs(p.X), MathF.Abs(p.Y), MathF.Abs(p.Z)) - half;
        return Vector3.ComponentMax(q, Vector3.Zero).Length + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0f);
    }

    [Fact]
    public void ACube_IsMeasuredInsideAndOut()
    {
        var field = MeshDistanceField.Build(Primitives.Cube(1f))!;
        ForEachPoint(field, (p, d) => Assert.Equal(ToBox(p, new Vector3(0.5f)), d, 0.001f));
    }

    [Fact]
    public void ASphere_IsMeasuredInsideAndOut()
    {
        var field = MeshDistanceField.Build(Primitives.Sphere(0.5f))!;
        ForEachPoint(field, (p, d) => Assert.Equal(p.Length - 0.5f, d, 0.01f));   // it has flat faces
    }

    [Fact]
    public void AFlatPlane_HasNoInside_AndFinerPointsAcrossIt()
    {
        var field = MeshDistanceField.Build(Primitives.Plane(60f, 60f))!;
        Assert.True(field.Step.Y < 0.2f * field.Step.X);
        ForEachPoint(field, (p, d) => Assert.Equal(ToBox(p, new Vector3(30f, 0f, 30f)), d, 0.001f));
    }

    [Fact]
    public void ARoomSeenFromInside_IsNotSolid()
    {
        var cube = Primitives.Cube(4f);
        var turned = new Mesh(cube.Vertices, cube.Indices.Chunk(3).SelectMany(t => new[] { t[0], t[2], t[1] }).ToArray());
        ForEachPoint(MeshDistanceField.Build(turned)!, (_, d) => Assert.True(d >= 0f));
    }

    [Fact]
    public void WhatHasNoSurface_HasNoField()
    {
        Assert.Null(MeshDistanceField.Build(new Mesh(new Vertex[3], new uint[] { 0, 1, 2 })));
        Assert.False(MeshDistanceField.Suits(Primitives.Grid()));
    }

    [Fact]
    public void AField_SurvivesItsFile_AndADamagedFileIsIgnored()
    {
        var field = MeshDistanceField.Build(Primitives.Torus())!;
        string file = Path.Combine(_folder, "torus.sdf");
        field.Save(file);
        var back = MeshDistanceField.TryLoad(file)!;
        Assert.Equal(field.Size, back.Size);
        Assert.Equal(field.Box.Min, back.Box.Min);
        Assert.Equal(field.Range, back.Range);
        Assert.Equal(field.Data, back.Data);
        Assert.Single(Directory.GetFiles(_folder));

        File.WriteAllBytes(file, File.ReadAllBytes(file)[..100]);
        Assert.Null(MeshDistanceField.TryLoad(file));
        File.WriteAllText(file, "not a field");
        Assert.Null(MeshDistanceField.TryLoad(file));
        Assert.Null(MeshDistanceField.TryLoad(file + "x"));
    }

    [Fact]
    public void TheStore_MeasuresAMeshOnce_AndFindsItAgainOnDisk()
    {
        using (var store = new MeshFieldStore(_folder))
        {
            store.Get(Primitives.Cube(1f), out _);
            store.Get(Primitives.Cube(1f), out _);   // another mesh, the same shape
            store.Wait();
            Assert.True(store.Get(Primitives.Cube(1f), out var field));
            Assert.NotNull(field);
            Assert.Equal(1, store.Built);
        }
        using var next = new MeshFieldStore(_folder);
        next.Get(Primitives.Cube(1f), out _);
        next.Wait();
        Assert.True(next.Get(Primitives.Cube(1f), out var again));
        Assert.NotNull(again);
        Assert.Equal(0, next.Built);
    }

    [Fact]
    public void AnEditedMesh_IsNotKeptUnderItsPassingKey_ButToolsFindItsContent()
    {
        var mesh = Primitives.Cube(1f);
        for (int i = 0; i < mesh.Vertices.Length; i++) mesh.Vertices[i].Position *= 2f;
        mesh.UpdateVertices();
        using var store = new MeshFieldStore(_folder);
        store.Get(mesh, out _);
        store.Wait();
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Equal(new Mesh(mesh.Vertices, mesh.Indices).GeometryKey, mesh.ContentKey);
    }

    [Fact]
    public void Trim_DeletesTheOldest()
    {
        for (int i = 0; i < 4; i++)
        {
            string file = Path.Combine(_folder, i + ".sdf");
            File.WriteAllBytes(file, new byte[100]);
            File.SetLastWriteTimeUtc(file, new DateTime(2020 + i, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        MeshFieldStore.Trim(_folder, most: 250);
        Assert.Equal(new[] { "2.sdf", "3.sdf" }, Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void TheAtlas_NeverGivesAPlaceTwice()
    {
        var atlas = new FieldAtlas();
        Assert.Null(atlas.Take(new Vector3i(8)));   // no size yet
        Assert.True(atlas.Grow());
        var taken = new HashSet<Vector3i>();
        var sizes = new[] { new Vector3i(16), new Vector3i(64, 8, 32), new Vector3i(24, 48, 8), new Vector3i(64) };
        for (int i = 0; atlas.Take(sizes[i % sizes.Length]) is { } corner; i++)
        {
            var end = corner + sizes[i % sizes.Length];
            Assert.True(end.X <= atlas.Size.X && end.Y <= atlas.Size.Y && end.Z <= atlas.Size.Z);
            for (int z = corner.Z; z < end.Z; z += 8)
                for (int y = corner.Y; y < end.Y; y += 8)
                    for (int x = corner.X; x < end.X; x += 8) Assert.True(taken.Add(new Vector3i(x, y, z)));
        }
        Assert.True(taken.Count > 16 * 16 * 16 / 2);
    }

    private static FieldBricks Bricks(out List<FieldBricks.Brick> taken)
    {
        var bricks = new FieldBricks();
        bricks.Reset(new Vector3i(4, 4, 4));
        for (int level = 0; level < SaailGrids.Levels; level++) bricks.Follow(level, Vector3i.Zero);
        taken = new List<FieldBricks.Brick>();
        return bricks;
    }

    [Fact]
    public void Bricks_AreMergedOnce_NewOnesFirst()
    {
        var bricks = Bricks(out var taken);
        bricks.Take(Vector3.Zero, _ => 1f, int.MaxValue, taken);
        Assert.Equal(3 * 64, taken.Count);
        Assert.Equal(0, bricks.EnteringCount);
        bricks.Take(Vector3.Zero, _ => 1f, int.MaxValue, taken);
        Assert.Empty(taken);

        bricks.Mark(new Aabb(new Vector3(-9f), new Vector3(9f)), 0, 1f, Vector3i.Zero);
        Assert.Equal(0, bricks.EnteringCount);     // out of date, but the right place
        bricks.Follow(1, new Vector3i(1, 0, 0));   // one layer enters
        Assert.Equal(16, bricks.EnteringCount);
        bricks.Take(Vector3.Zero, _ => 1f, 16, taken);
        Assert.All(taken, b => Assert.Equal((1, 4), (b.Level, b.At.X)));
        Assert.Equal(64, bricks.DirtyCount);
        Assert.Equal(0, bricks.EnteringCount);
        bricks.Follow(0, new Vector3i(0, 1, 0));   // of the marked ones, a layer leaves
        Assert.Equal((64, 16), (bricks.DirtyCount, bricks.EnteringCount));
    }

    [Fact]
    public void AChange_ReachesTheBricksWithinASpacing()
    {
        var bricks = Bricks(out var taken);
        bricks.Take(Vector3.Zero, _ => 2f, int.MaxValue, taken);
        // Around probe 1 (at 2 m): its distances end 2 m away, in the bricks of probes 0 to 2
        bricks.Mark(new Aabb(new Vector3(1.9f), new Vector3(2.1f)), 0, 2f, Vector3i.Zero);
        Assert.Equal(27, bricks.DirtyCount);
        bricks.Mark(new Aabb(new Vector3(90f), new Vector3(91f)), 0, 2f, Vector3i.Zero);   // out of reach
        Assert.Equal(27, bricks.DirtyCount);
    }

    [Fact]
    public void Bodies_ReportWhatChanged_AndLeaveOutWhatDoesNotBelong()
    {
        using var store = new MeshFieldStore(null);
        var bodies = new FieldBodies();
        var box = new GameObject(Primitives.Cube(1f), new Vector3(5f, 0f, 0f));
        var glass = new GameObject(Primitives.Cube(1f), Vector3.Zero);
        glass.Material.Color = new Color4(1f, 1f, 1f, 0.5f);
        var land = new Terrain(10f, 10f, 8);
        var all = new List<GameObject> { box, glass, land.Object };
        var terrains = new[] { land };

        bodies.Look(all, terrains, store);
        store.Wait();
        Assert.True(bodies.Look(all, terrains, store));
        Assert.Single(bodies.Bodies);
        Assert.False(bodies.Look(all, terrains, store));

        box.Position += Vector3.UnitX;
        Assert.True(bodies.Look(all, terrains, store));
        Assert.Equal(new[] { 5f, 6f }, bodies.Changes.Select(c => c.Center.X));   // where it was, and where it is

        all.Remove(box);
        Assert.True(bodies.Look(all, terrains, store));
        Assert.Equal(6f, Assert.Single(bodies.Changes).Center.X);
        Assert.Empty(bodies.Bodies);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void AGame_ShipsTheFieldsOfItsMeshes_IfItUsesSaail(bool saail, int expected)
    {
        File.WriteAllText(Path.Combine(_folder, ProjectPaths.ProjectFileName), "{\"Name\":\"T\"}");
        var paths = ProjectPaths.Open(_folder, out _)!;
        var scene = new Scene { Simulate = false };
        scene.Volume.Set("Saail", "Enabled", saail);
        scene.Add(new GameObject(Primitives.Cube(1f), Vector3.Zero));
        scene.Add(new GameObject(Primitives.Cube(1f), Vector3.One));
        scene.Add(new GameObject(Primitives.Cone(), Vector3.One) { Visible = false });
        scene.Add(new Terrain(10f, 10f, 8));

        string shipped = Path.Combine(_folder, "out");
        var assets = new AssetShipper(shipped, paths, new List<string>());
        Assert.Equal(expected, DistanceFieldExporter.Write(new[] { scene }, assets, cache: null));
        string cube = Path.Combine(shipped, MeshFieldStore.GameFolder, MeshFieldStore.FileName(Primitives.Cube(1f).GeometryKey));
        Assert.Equal(saail, MeshDistanceField.TryLoad(cube) != null);
    }
}
