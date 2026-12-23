// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.IO.Compression;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// How far every point of a small grid around a mesh is from its surface, in the mesh's own units: negative inside. SAAIL
/// merges those of the objects around the camera into one field of the scene (<see cref="GlobalField"/>). An open mesh
/// (a sheet, a leaf) has no inside, so its distances stay positive on both sides.
/// </summary>
internal sealed class MeshDistanceField
{
    /// <summary>The number of points along each axis is a multiple of this (the cells of <see cref="FieldAtlas"/>).</summary>
    public const int CellSize = 8;

    public const int MaxSide = 64;

    /// <summary>A flat mesh gets finer steps across it, but not finer than this share of the longest side's.</summary>
    private const float ThinnestStep = 1f / 8f;

    private const string Magic = "SDFM";
    private const int Version = 1;   // raise it when Build changes: files of another version are not used

    /// <summary>Points along each axis.</summary>
    public Vector3i Size { get; }

    /// <summary>The box the points divide into equal cells, each point in the middle of its own. A step larger than the mesh.</summary>
    public Aabb Box { get; }

    /// <summary>The distance <see cref="short.MaxValue"/> stands for.</summary>
    public float Range { get; }

    /// <summary>The distances, x first, as shares of <see cref="Range"/>.</summary>
    public short[] Data { get; }

    public MeshDistanceField(Vector3i size, Aabb box, float range, short[] data)
    {
        Size = size;
        Box = box;
        Range = range;
        Data = data;
    }

    public Vector3 Step => Box.Size / (Vector3)Size;

    public Vector3 PointOf(int x, int y, int z) => Box.Min + (new Vector3(x, y, z) + new Vector3(0.5f)) * Step;

    public float this[int x, int y, int z] => Data[x + Size.X * (y + Size.Y * z)] * Range / short.MaxValue;

    /// <summary>True if a mesh can have a field: triangles that no bones move.</summary>
    public static bool Suits(Mesh mesh) =>
        mesh.PrimitiveType == PrimitiveType.Triangles && mesh.Skin == null && mesh.Indices.Length >= 3;

    /// <summary>Measures a mesh. Slow for a detailed one (up to seconds): see <see cref="MeshFieldStore"/>. Null if it has no size.</summary>
    public static MeshDistanceField? Build(Mesh mesh)
    {
        var bounds = mesh.Bounds;
        float longest = MathF.Max(bounds.Size.X, MathF.Max(bounds.Size.Y, bounds.Size.Z));
        if (!Suits(mesh) || !float.IsFinite(longest) || longest <= 1e-6f) return null;

        int triangles = mesh.Indices.Length / 3;
        // A simple shape needs few points; a flat one gets by with a few layers of them, so they can be closer together
        int most = 1024 * (triangles <= 12 ? 32 : triangles <= 300 ? 64 : triangles <= 20_000 ? 128 : 256);
        int side = MaxSide;
        Layout(bounds, longest, side, out var size, out var box);
        while (size.X * size.Y * size.Z > most) Layout(bounds, longest, side -= CellSize, out size, out box);
        var step = box.Size / (Vector3)size;

        var bvh = TriangleBvh.FromTriangles(Corners(mesh, MathF.Min(step.X, MathF.Min(step.Y, step.Z)) * 0.25f));
        var distances = Distances(bvh, size, box, step);
        MakeInsideNegative(bvh, distances, size, box, step, longest);

        float range = 0f;
        foreach (float d in distances) range = MathF.Max(range, MathF.Abs(d));
        if (!float.IsFinite(range) || range <= 0f) return null;
        var data = new short[distances.Length];
        for (int i = 0; i < data.Length; i++) data[i] = (short)MathF.Round(distances[i] / range * short.MaxValue);
        return new MeshDistanceField(size, box, range, data);
    }

    private static void Layout(Aabb bounds, float longest, int side, out Vector3i size, out Aabb box)
    {
        size = default;
        var min = bounds.Min;
        var max = bounds.Max;
        float step = longest / (side - 2);
        for (int axis = 0; axis < 3; axis++)
        {
            float length = bounds.Size[axis];
            // A point more on both sides, and at least six across a thin mesh
            int count = Math.Clamp((int)MathF.Ceiling(length / step - 0.001f) + 2, CellSize, side);
            count = (count + CellSize - 1) / CellSize * CellSize;
            float fine = MathF.Max(length / (count - 2), step * ThinnestStep);
            float middle = (min[axis] + max[axis]) * 0.5f;
            size[axis] = count;
            min[axis] = middle - fine * count * 0.5f;
            max[axis] = middle + fine * count * 0.5f;
        }
        box = new Aabb(min, max);
    }

    /// <summary>The corners of the triangles, of a simplified version if it strays less than <paramref name="error"/> from the mesh.</summary>
    private static Vector3[] Corners(Mesh mesh, float error)
    {
        var indices = mesh.Indices;
        foreach (var lod in mesh.Lods)
        {
            if (lod.Error > error || lod.ExtraVertices.Length > 0) break;
            indices = lod.Indices;
        }
        var corners = new Vector3[indices.Length / 3 * 3];
        for (int i = 0; i < corners.Length; i++) corners[i] = mesh.Vertices[indices[i]].Position;
        return corners;
    }

    private static float[] Distances(TriangleBvh bvh, Vector3i size, Aabb box, Vector3 step)
    {
        var distances = new float[size.X * size.Y * size.Z];
        for (int z = 0, i = 0; z < size.Z; z++)
            for (int y = 0; y < size.Y; y++)
                for (int x = 0; x < size.X; x++, i++)
                {
                    // A neighbour is a step away, so its distance plus a step is as far as this one's can be
                    float most = float.MaxValue;
                    if (x > 0) most = distances[i - 1] + step.X;
                    if (y > 0) most = MathF.Min(most, distances[i - size.X] + step.Y);
                    if (z > 0) most = MathF.Min(most, distances[i - size.X * size.Y] + step.Z);
                    most = most == float.MaxValue ? box.Size.Length * 2f : most * 1.0001f;
                    distances[i] = bvh.Distance(box.Min + (new Vector3(x, y, z) + new Vector3(0.5f)) * step, most);
                }
        return distances;
    }

    /// <summary>
    /// A point is inside if rays from it mostly end on the back of a triangle. Only few are asked: between two neighbours
    /// that are further from the surface than from each other there is no surface, so they are on the same side.
    /// </summary>
    private static void MakeInsideNegative(TriangleBvh bvh, float[] distances, Vector3i size, Aabb box, Vector3 step, float longest)
    {
        var known = new bool[distances.Length];
        var pending = new Stack<int>();
        int row = size.X, layer = size.X * size.Y;
        for (int start = 0; start < distances.Length; start++)
        {
            if (known[start]) continue;
            var p = box.Min + (new Vector3(start % row, start / row % size.Y, start / layer) + new Vector3(0.5f)) * step;
            bool inside = distances[start] > longest * 1e-6f && IsInside(bvh, p);
            known[start] = true;
            pending.Push(start);
            while (pending.TryPop(out int i))
            {
                float d = distances[i];
                if (inside) distances[i] = -d;
                int x = i % row, y = i / row % size.Y, z = i / layer;
                if (x > 0) Spread(i - 1, d, step.X);
                if (x < size.X - 1) Spread(i + 1, d, step.X);
                if (y > 0) Spread(i - row, d, step.Y);
                if (y < size.Y - 1) Spread(i + row, d, step.Y);
                if (z > 0) Spread(i - layer, d, step.Z);
                if (z < size.Z - 1) Spread(i + layer, d, step.Z);
            }
        }

        void Spread(int to, float distance, float apart)
        {
            if (known[to] || MathF.Max(distance, distances[to]) <= apart) return;
            known[to] = true;
            pending.Push(to);
        }
    }

    private static readonly Vector3[] Rays = PairsOfRays();

    // In opposite pairs: behind a flat sheet no more than half of them can hit its back
    private static bool IsInside(TriangleBvh bvh, Vector3 p)
    {
        int back = 0;
        foreach (var ray in Rays)
            if (bvh.Raycast(p, ray, out _, out bool front) && !front) back++;
        return back > Rays.Length / 2;
    }

    private static Vector3[] PairsOfRays()
    {
        const int pairs = 8;
        var rays = new Vector3[pairs * 2];
        for (int i = 0; i < pairs; i++)
        {
            float y = (i + 0.5f) / pairs, around = i * 2.3999632f + 0.3f, r = MathF.Sqrt(1f - y * y);
            rays[2 * i] = new Vector3(MathF.Cos(around) * r, y, MathF.Sin(around) * r);
            rays[2 * i + 1] = -rays[2 * i];
        }
        return rays;
    }

    // ---- file ------------------------------------------------------------------------------------

    /// <summary>Writes the field, compressed. The file appears whole or not at all.</summary>
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
                {
                    writer.Write(Magic.ToCharArray());
                    writer.Write(Version);
                    for (int i = 0; i < 3; i++) writer.Write(Size[i]);
                    for (int i = 0; i < 3; i++) writer.Write(Box.Min[i]);
                    for (int i = 0; i < 3; i++) writer.Write(Box.Max[i]);
                    writer.Write(Range);
                }
                using var packed = new DeflateStream(stream, CompressionLevel.Optimal);
                packed.Write(MemoryMarshal.AsBytes<short>(Data));
            }
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>Reads a field, or null if the file is missing, damaged or of another version.</summary>
    public static MeshDistanceField? TryLoad(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = File.OpenRead(file);
            using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII);
            if (new string(reader.ReadChars(Magic.Length)) != Magic || reader.ReadInt32() != Version) return null;
            var size = new Vector3i(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            var min = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var max = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            float range = reader.ReadSingle();
            for (int i = 0; i < 3; i++)
                if (size[i] is < CellSize or > MaxSide || size[i] % CellSize != 0 || !(max[i] > min[i])) return null;
            if (!(range > 0f) || !float.IsFinite(range)) return null;
            var data = new short[size.X * size.Y * size.Z];
            using var packed = new DeflateStream(stream, CompressionMode.Decompress);
            packed.ReadExactly(MemoryMarshal.AsBytes<short>(data));
            return new MeshDistanceField(size, new Aabb(min, max), range, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
