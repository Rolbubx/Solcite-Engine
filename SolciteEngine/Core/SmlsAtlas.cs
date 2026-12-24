// Proprietary (SMLS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>A square of the shadow atlas, in texels.</summary>
internal readonly record struct SmlsTile(int X, int Y, int Size);

/// <summary>
/// The space of the SMLS shadow atlas, without the GPU side: one square texture cut into square tiles whose sides are powers
/// of two, each split from a larger one and merged back with its three neighbours when all four are free (a quadtree).
/// A tile stays where it is for as long as its light keeps it, so what was drawn into it can be kept.
/// </summary>
internal sealed class SmlsAllocator
{
    public const int MinTile = 128;

    private readonly List<SortedSet<(int y, int x)>> _free = new();   // per level: MinTile << level

    public SmlsAllocator(int size)
    {
        Size = size;
        for (int side = MinTile; side <= size; side *= 2) _free.Add(new());
        _free[^1].Add((0, 0));
    }

    public int Size { get; }

    public bool TryAllocate(int size, out SmlsTile tile)
    {
        tile = default;
        int level = Level(size), from = level;
        while (from < _free.Count && _free[from].Count == 0) from++;
        if (from >= _free.Count) return false;

        var (y, x) = _free[from].Min;
        _free[from].Remove((y, x));
        while (from > level)   // keep the first quarter, free the other three
        {
            int half = MinTile << --from;
            _free[from].Add((y, x + half));
            _free[from].Add((y + half, x));
            _free[from].Add((y + half, x + half));
        }
        tile = new SmlsTile(x, y, size);
        return true;
    }

    public void Free(SmlsTile tile)
    {
        int level = Level(tile.Size), x = tile.X, y = tile.Y;
        for (; level < _free.Count - 1; level++)
        {
            int side = MinTile << level;
            int left = x / (side * 2) * side * 2, top = y / (side * 2) * side * 2;
            Span<(int y, int x)> quarters = stackalloc (int, int)[] { (top, left), (top, left + side), (top + side, left), (top + side, left + side) };
            bool all = true;
            foreach (var quarter in quarters)
                if (quarter != (y, x) && !_free[level].Contains(quarter)) all = false;
            if (!all) break;
            foreach (var quarter in quarters) _free[level].Remove(quarter);
            (x, y) = (left, top);
        }
        _free[level].Add((y, x));
    }

    private static int Level(int size) => System.Numerics.BitOperations.Log2((uint)(size / MinTile));
}

/// <summary>How SMLS sizes the tiles, and the views the shadow maps are drawn from.</summary>
internal static class SmlsAtlas
{
    /// <summary>The largest tile of a spot light, and of each of the six faces of a point light.</summary>
    public const int MaxSpotTile = 1024, MaxPointTile = 512;

    /// <summary>The atlas starts at the first size and grows to the second when the lights ask for more (it never shrinks).</summary>
    public const int SmallSize = 2048, FullSize = 4096;

    /// <summary>Near plane of every shadow map (smls_shadow.glsl linearises depth with it).</summary>
    public const float Near = 0.1f;

    /// <summary>
    /// The tile side for a light that spans <paramref name="pixels"/> on screen: the nearest power of two. It only leaves
    /// <paramref name="current"/> (0 = none) once well past the halfway point, so a light on the edge between two sizes is
    /// not redrawn every other frame.
    /// </summary>
    public static int TileSize(float pixels, int current, int most)
    {
        float exact = MathF.Log2(MathF.Max(pixels, 1f));
        if (current > 0 && MathF.Abs(exact - MathF.Log2(current)) < 0.65f) return Math.Min(current, most);
        return (int)Math.Clamp(MathF.Pow(2f, MathF.Round(exact)), SmlsAllocator.MinTile, most);
    }

    /// <summary>
    /// Shrinks the tiles until they all fit in <paramref name="capacity"/> texels: the largest ones first, the least
    /// important of them first; once all are as small as can be, the least important lights get none (size 0).
    /// </summary>
    /// <param name="sizes">Each light's tile side, in order of importance, most important first.</param>
    /// <param name="faces">How many tiles of that side each light needs.</param>
    public static void Fit(Span<int> sizes, ReadOnlySpan<int> faces, long capacity)
    {
        long used = 0;
        for (int i = 0; i < sizes.Length; i++) used += (long)faces[i] * sizes[i] * sizes[i];
        for (int side = MaxSpotTile; side > SmlsAllocator.MinTile && used > capacity; side /= 2)
            for (int i = sizes.Length - 1; i >= 0 && used > capacity; i--)
            {
                if (sizes[i] != side) continue;
                used -= (long)faces[i] * side * side * 3 / 4;
                sizes[i] = side / 2;
            }
        for (int i = sizes.Length - 1; i >= 0 && used > capacity; i--)
        {
            used -= (long)faces[i] * sizes[i] * sizes[i];
            sizes[i] = 0;
        }
    }

    /// <summary>World to the spot's clip space, and the tangent of half its field of view.</summary>
    public static Matrix4 SpotMatrix(SpotLight spot, out float tanHalfFov)
    {
        float halfFov = Math.Clamp(spot.OuterAngle * 1.08f, 5f, 85f) * MathUtil.Deg2Rad;   // a little wider than the cone: the soft edge is filtered
        tanHalfFov = MathF.Tan(halfFov);
        var up = MathF.Abs(spot.Direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4.LookAt(spot.Position, spot.Position + spot.Direction, up);
        var projection = Matrix4.CreatePerspectiveFieldOfView(halfFov * 2f, 1f, Near, MathF.Max(spot.Range, Near + 1f));
        return view * projection;
    }

    // +X, -X, +Y, -Y, +Z, -Z, as pointShadow in smls_shadow.glsl picks them
    private static readonly Vector3[] Faces = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };

    /// <summary>
    /// World to the clip space of one face of the cube around a point light. A face covers a little more than 90 degrees:
    /// two texels on every side, for the filter to read across the edge.
    /// </summary>
    public static Matrix4 PointMatrix(PointLight light, int face, int tileSize)
    {
        float tanHalf = tileSize / (tileSize - 4f);
        var up = face is 2 or 3 ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4.LookAt(light.Position, light.Position + Faces[face], up);
        var projection = Matrix4.CreatePerspectiveFieldOfView(2f * MathF.Atan(tanHalf), 1f, Near, MathF.Max(light.Range, Near + 1f));
        return view * projection;
    }
}
