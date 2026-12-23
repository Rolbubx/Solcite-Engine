// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>Which parts of the texture that holds the meshes' distance fields are taken. Counts in cells of <see cref="MeshDistanceField.CellSize"/> points.</summary>
internal sealed class FieldAtlas
{
    // Sizes to grow through, in points: 4 MB to 64 MB at 2 bytes each
    private static readonly Vector3i[] Sizes = { new(128, 128, 128), new(256, 256, 128), new(256, 256, 256), new(512, 256, 256) };

    private bool[] _taken = Array.Empty<bool>();
    private int _size = -1;

    /// <summary>Points along each axis.</summary>
    public Vector3i Size => _size < 0 ? Vector3i.Zero : Sizes[_size];

    public Vector3i Cells => Size / MeshDistanceField.CellSize;

    /// <summary>Takes the next larger size and forgets everything. False at the largest.</summary>
    public bool Grow()
    {
        if (_size == Sizes.Length - 1) return false;
        _size++;
        Clear();
        return true;
    }

    public void Clear() => _taken = new bool[Cells.X * Cells.Y * Cells.Z];

    /// <summary>Takes a free box of <paramref name="size"/> points. Null if there is none.</summary>
    public Vector3i? Take(Vector3i size)
    {
        var need = size / MeshDistanceField.CellSize;
        var cells = Cells;
        for (int z = 0; z + need.Z <= cells.Z; z++)
            for (int y = 0; y + need.Y <= cells.Y; y++)
                for (int x = 0; x + need.X <= cells.X; x++)
                {
                    int blocked = Blocked(new Vector3i(x, y, z), need);
                    if (blocked < 0)
                    {
                        Mark(new Vector3i(x, y, z), need);
                        return new Vector3i(x, y, z) * MeshDistanceField.CellSize;
                    }
                    x = blocked;   // nothing fits before the taken cell either
                }
        return null;
    }

    /// <summary>The x of a taken cell in the way, or -1.</summary>
    private int Blocked(Vector3i at, Vector3i need)
    {
        var cells = Cells;
        for (int z = at.Z; z < at.Z + need.Z; z++)
            for (int y = at.Y; y < at.Y + need.Y; y++)
                for (int x = at.X + need.X - 1; x >= at.X; x--)
                    if (_taken[x + cells.X * (y + cells.Y * z)]) return x;
        return -1;
    }

    private void Mark(Vector3i at, Vector3i need)
    {
        var cells = Cells;
        for (int z = at.Z; z < at.Z + need.Z; z++)
            for (int y = at.Y; y < at.Y + need.Y; y++)
                Array.Fill(_taken, true, at.X + cells.X * (y + cells.Y * z), need.X);
    }
}
