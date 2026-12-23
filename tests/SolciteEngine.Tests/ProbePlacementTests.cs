using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

public sealed class ProbePlacementTests
{
    private static readonly Vector3 Cell = new(2f);

    public ProbePlacementTests() => Mesh.Headless = true;

    private static GameObject Box(Vector3 centre, Vector3 size) => new(Primitives.Cube(1f), centre) { Scale = size };

    /// <summary>A closed room: 8 x 4 x 8 m inside, standing on y = 0, walls 0.2 m thick.</summary>
    private static List<GameObject> Room() => new()
    {
        Box(new(0f, -0.1f, 0f), new(8.4f, 0.2f, 8.4f)), Box(new(0f, 4.1f, 0f), new(8.4f, 0.2f, 8.4f)),
        Box(new(4.1f, 2f, 0f), new(0.2f, 4f, 8.4f)), Box(new(-4.1f, 2f, 0f), new(0.2f, 4f, 8.4f)),
        Box(new(0f, 2f, 4.1f), new(8.4f, 4f, 0.2f)), Box(new(0f, 2f, -4.1f), new(8.4f, 4f, 0.2f)),
    };

    private static ProbePlacement Place(IrradianceVolume volume, params GameObject[] objects) =>
        new(volume, objects, Array.Empty<Terrain>());

    [Theory]
    [InlineData(0f)]      // the box is the room
    [InlineData(0.05f)]   // its faces are in the walls
    [InlineData(0.1f)]
    [InlineData(0.15f)]
    [InlineData(0.2f)]    // on their outer side
    public void ProbesInTheWallsOfARoom_MoveInside(float margin)
    {
        var size = new Vector3(8f, 4f, 8f) + new Vector3(2f * margin);
        var volume = new IrradianceVolume(new Vector3(0f, 2f, 0f)) { Size = size, Spacing = 2f };
        var placement = Place(volume, Room().ToArray());
        var counts = volume.ProbeCounts;
        var cell = size / new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1);
        for (int z = 0; z < counts.Z; z++)
            for (int y = 0; y < counts.Y; y++)
                for (int x = 0; x < counts.X; x++)
                {
                    var point = volume.ProbePosition(x, y, z);
                    var shift = placement.Find(point, cell, volume.Position);
                    Assert.NotNull(shift);
                    var p = point + shift.Value;
                    Assert.True(MathF.Abs(p.X) < 3.9f && MathF.Abs(p.Z) < 3.9f && p.Y > 0.1f && p.Y < 3.9f, $"{point} went to {p}");
                }
    }

    [Fact]
    public void ProbesInTheOpen_StayWhereTheyAre()
    {
        var volume = new IrradianceVolume(new Vector3(0f, 2f, 0f)) { Size = new Vector3(8f, 4f, 8f) };
        Assert.Equal(Vector3.Zero, Place(volume, Room().ToArray()).Find(new Vector3(0f, 2f, 0f), Cell, volume.Position));
        Assert.Equal(Vector3.Zero, Place(volume).Find(new Vector3(4f, 0f, 4f), Cell, volume.Position));
    }

    [Fact]
    public void AProbeDeepInsideSomethingSolid_IsLeftOut()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(8f) };
        Assert.Null(Place(volume, Box(Vector3.Zero, new Vector3(6f))).Find(Vector3.Zero, Cell, volume.Position));
    }

    [Fact]
    public void AMirroredObject_IsInsideOut_AsItIsDrawn()
    {
        // A negative scale turns the triangles around: the probes' pictures show its inner faces and not its outer ones
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(8f) };
        var placement = Place(volume, Box(Vector3.Zero, new Vector3(-6f, 6f, 6f)));
        Assert.Equal(Vector3.Zero, placement.Find(new Vector3(2f, 0f, 0f), Cell, volume.Position));
        Assert.NotEqual(Vector3.Zero, placement.Find(new Vector3(3.3f, 0f, 0f), Cell, volume.Position));
    }

    [Fact]
    public void OnlyWhatStandsAroundAProbe_PlacesItAgain()
    {
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(16f) };
        var near = Box(new Vector3(1f, 0f, 0f), Vector3.One);
        var far = Box(new Vector3(6f, 0f, 0f), Vector3.One);
        int Hash() => Place(volume, near, far).HashAround(Vector3.Zero, Cell);
        int first = Hash();
        far.Transform.Position = new Vector3(7f, 0f, 0f);
        Assert.Equal(first, Hash());
        near.Transform.Position = new Vector3(1.2f, 0f, 0f);
        Assert.NotEqual(first, Hash());
    }

    [Fact]
    public void AProbeOnAFlatFloor_IsLifted()
    {
        var floor = new GameObject(Primitives.Plane(20f, 20f, 1), 0, 0, 0);
        var volume = new IrradianceVolume(new Vector3(0f, 2f, 0f)) { Size = new Vector3(8f, 4f, 8f) };
        var shift = Place(volume, floor).Find(Vector3.Zero, Cell, volume.Position);
        Assert.True(shift is { Y: > 0.1f }, $"{shift}");
    }

    [Fact]
    public void AProbeUnderTheTerrain_IsLifted_OrLeftOut()
    {
        var terrain = new Terrain(40f, 40f, 16);
        var volume = new IrradianceVolume(Vector3.Zero) { Size = new Vector3(8f) };
        var placement = new ProbePlacement(volume, new[] { terrain.Object }, new[] { terrain });
        Assert.True(placement.Find(new Vector3(0f, -0.3f, 0f), Cell, volume.Position) is { Y: > 0.3f });
        Assert.Null(placement.Find(new Vector3(0f, -3f, 0f), Cell, volume.Position));
    }
}
