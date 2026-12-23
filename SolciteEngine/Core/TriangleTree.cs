// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The triangles of a mesh in a tree of boxes, laid out for rays on the GPU (Shaders/triangles.glsl; <see cref="TriangleScene"/>
/// sends them there). Splits are chosen by the surface area heuristic over bins (Wald, "On fast construction of SAH-based
/// bounding volume hierarchies", 2007). <see cref="TriangleBvh"/> is the one for the CPU: collisions and picking.
/// </summary>
internal sealed class TriangleTree
{
    /// <summary>
    /// Two boxes and what is in them. A link from 0 up is another node, always a later one; below 0 a leaf:
    /// <c>~(first &lt;&lt; 3 | count - 1)</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Node
    {
        public Vector3 LeftMin;
        public int Left;
        public Vector3 LeftMax;
        public int Right;
        public Vector3 RightMin;
        private int _pad0;
        public Vector3 RightMax;
        private int _pad1;
    }

    /// <summary>A corner and the two edges from it, and where its corners are on the texture (two halves each).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Triangle
    {
        public Vector3 A;
        public uint UvA;
        public Vector3 AB;
        public uint UvB;
        public Vector3 AC;
        public uint UvC;

        public Triangle(Vector3 a, Vector3 b, Vector3 c) => (A, AB, AC, UvA, UvB, UvC) = (a, b - a, c - a, 0, 0, 0);
    }

    public const int NodeSize = 64, TriangleSize = 48;

    /// <summary>Levels of nodes a tree may have at most: the shader's stack holds one entry per level.</summary>
    public const int MaxDepth = 32;

    /// <summary>A mesh with more triangles goes in as one of its simplified versions, if it has any.</summary>
    public const int MostTriangles = 400_000;

    private const int LeafSize = 4;     // at most 8: see Node
    private const int Bins = 16;
    private const uint Magic = 0x45525453;   // "STRE"
    private const int Version = 3;           // raise it when Build changes: files of another version are not used

    public Node[] Nodes { get; }
    public Triangle[] Triangles { get; }
    public Aabb Bounds { get; }

    /// <summary>The colour of each triangle (square roots, 8 bits each) from its vertices; none if all are white.</summary>
    public uint[] Colors { get; }

    private readonly int[] _order;   // which triangle of the mesh each one is

    private TriangleTree(Node[] nodes, Triangle[] triangles, uint[] colors, int[] order, Aabb bounds) =>
        (Nodes, Triangles, Colors, _order, Bounds) = (nodes, triangles, colors, order, bounds);

    /// <summary>True if a mesh can have a tree: triangles that no bones move.</summary>
    public static bool Suits(Mesh mesh) => MeshDistanceField.Suits(mesh);

    /// <summary>The corners of the triangles rays meet, three each.</summary>
    public static Vector3[] Corners(Mesh mesh)
    {
        var corners = Array.Empty<Vector3>();
        ForCorners(mesh, count => corners = new Vector3[count], (int i, in Vertex v) => corners[i] = v.Position);
        return corners;
    }

    /// <summary>How many triangles rays meet, those without a surface included.</summary>
    public static int CountOf(Mesh mesh) => VersionOf(mesh).Indices.Length / 3;

    private static (uint[] Indices, Vertex[] Extra) VersionOf(Mesh mesh)
    {
        var (indices, extra) = (mesh.Indices, Array.Empty<Vertex>());
        foreach (var lod in mesh.Lods)
        {
            if (indices.Length / 3 <= MostTriangles) break;
            (indices, extra) = (lod.Indices, lod.ExtraVertices);
        }
        return (indices, extra);
    }

    private delegate void Take(int corner, in Vertex vertex);

    private static void ForCorners(Mesh mesh, Action<int> begin, Take take)
    {
        var (indices, extra) = VersionOf(mesh);
        var vertices = mesh.Vertices;
        int count = indices.Length / 3 * 3;
        begin(count);
        for (int i = 0; i < count; i++)
        {
            uint at = indices[i];
            take(i, at < vertices.Length ? vertices[at] : extra[at - vertices.Length]);
        }
    }

    /// <summary>The corners of a mesh, where they are on the texture, and their colours (null if all are white).</summary>
    private readonly record struct Source(Vector3[] Corners, Vector2[]? Uvs, Vector3[]? Colors)
    {
        public static Source Of(Mesh mesh)
        {
            Vector3[] corners = null!;
            Vector2[] uvs = null!;
            Vector3[] colors = null!;
            bool white = true;
            ForCorners(mesh, count => (corners, uvs, colors) = (new Vector3[count], new Vector2[count], new Vector3[count]), (int i, in Vertex v) =>
            {
                corners[i] = v.Position;
                uvs[i] = v.UV;
                colors[i] = v.Color.Xyz;
                white &= v.Color.Xyz == Vector3.One;
            });
            return new Source(corners, uvs, white ? null : colors);
        }

        public int Count => Corners.Length / 3;

        public bool HasSurface(int triangle)
        {
            Vector3 a = Corners[triangle * 3];
            float area = Vector3.Cross(Corners[triangle * 3 + 1] - a, Corners[triangle * 3 + 2] - a).LengthSquared;
            return area > 0f && float.IsFinite(area);
        }

        public Aabb BoxOf(int triangle)
        {
            Vector3 a = Corners[triangle * 3], b = Corners[triangle * 3 + 1], c = Corners[triangle * 3 + 2];
            return new Aabb(Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
        }

        public Triangle TriangleAt(int triangle)
        {
            int i = triangle * 3;
            var made = new Triangle(Corners[i], Corners[i + 1], Corners[i + 2]);
            if (Uvs != null) (made.UvA, made.UvB, made.UvC) = PackUvs(Uvs[i], Uvs[i + 1], Uvs[i + 2]);
            return made;
        }

        public uint ColorAt(int triangle) => PackColor((Colors![triangle * 3] + Colors[triangle * 3 + 1] + Colors[triangle * 3 + 2]) / 3f);
    }

    /// <summary>The tree of a mesh, with its places on the texture and its colours. Null if no triangle has a surface.</summary>
    public static TriangleTree? Build(Mesh mesh) => Build(Source.Of(mesh));

    /// <summary>Null if there is no triangle with a surface.</summary>
    public static TriangleTree? Build(Vector3[] corners) => Build(new Source(corners, null, null));

    private static TriangleTree? Build(Source source)
    {
        var triangles = new List<int>(source.Count);
        var boxes = new List<Aabb>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            if (!source.HasSurface(i)) continue;
            triangles.Add(i);
            boxes.Add(source.BoxOf(i));
        }
        if (triangles.Count == 0) return null;
        var nodes = BuildNodes(boxes.ToArray(), LeafSize, MaxDepth, out var order);
        for (int i = 0; i < order.Length; i++) order[i] = triangles[order[i]];
        return Fill(nodes, order, source);
    }

    /// <summary>Puts the triangles of a mesh in the order of the leaves.</summary>
    private static TriangleTree Fill(Node[] nodes, int[] order, Source source)
    {
        var triangles = new Triangle[order.Length];
        var colors = source.Colors == null ? Array.Empty<uint>() : new uint[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            triangles[i] = source.TriangleAt(order[i]);
            if (colors.Length > 0) colors[i] = source.ColorAt(order[i]);
        }
        return new TriangleTree(nodes, triangles, colors, order, BoxOf(nodes[0]));
    }

    private static Aabb BoxOf(in Node node)
    {
        var left = new Aabb(node.LeftMin, node.LeftMax);
        return node.RightMin == Nowhere ? left : left.Encapsulate(new Aabb(node.RightMin, node.RightMax));
    }

    private static (uint A, uint B, uint C) PackUvs(Vector2 a, Vector2 b, Vector2 c)
    {
        // Halves get coarse far from 0; textures repeat
        var low = Vector2.ComponentMin(a, Vector2.ComponentMin(b, c));
        var shift = new Vector2(MathF.Abs(low.X) > 32f ? MathF.Floor(low.X) : 0f, MathF.Abs(low.Y) > 32f ? MathF.Floor(low.Y) : 0f);
        return (Pack(a - shift), Pack(b - shift), Pack(c - shift));

        static uint Pack(Vector2 v) => Bits(v.X) | (uint)Bits(v.Y) << 16;
        static ushort Bits(float x) => float.IsFinite(x) ? BitConverter.HalfToUInt16Bits((System.Half)Math.Clamp(x, -60000f, 60000f)) : (ushort)0;
    }

    private static uint PackColor(Vector3 color)
    {
        return Byte(color.X) | Byte(color.Y) << 8 | Byte(color.Z) << 16 | 255u << 24;
        static uint Byte(float x) => x > 0f ? (uint)(MathF.Sqrt(MathF.Min(x, 1f)) * 255f + 0.5f) : 0u;   // 0 for NaN too
    }

    /// <summary>A tree over any boxes. Its leaves name places in <paramref name="order"/>, which holds indices of boxes.</summary>
    public static Node[] BuildNodes(Aabb[] boxes, int leafSize, int maxDepth, out int[] order)
    {
        var builder = new Builder(boxes, leafSize);
        order = builder.Order;
        if (boxes.Length == 0) return Array.Empty<Node>();
        if (builder.Need(boxes.Length) > maxDepth) throw new ArgumentException("Too many boxes for a tree of that depth.");
        if (boxes.Length == 1)
        {
            // The other side is an empty box out of reach. Should a ray meet it all the same, it finds the same leaf.
            return new[] { new Node { LeftMin = boxes[0].Min, LeftMax = boxes[0].Max, Left = Leaf(0, 1), RightMin = Nowhere, RightMax = Nowhere, Right = Leaf(0, 1) } };
        }
        builder.Split(0, boxes.Length, maxDepth);
        return builder.Nodes.ToArray();
    }

    private static readonly Vector3 Nowhere = new(1e30f);

    private static int Leaf(int first, int count) => ~(first << 3 | (count - 1));

    public static (int First, int Count) LeafOf(int link) => (~link >> 3, (~link & 7) + 1);

    private sealed class Builder
    {
        public readonly List<Node> Nodes = new();
        public readonly int[] Order;
        private readonly Aabb[] _boxes;
        private readonly Vector3[] _centres;
        private readonly int _leafSize;
        private readonly Aabb[] _binBoxes = new Aabb[Bins];
        private readonly int[] _binCounts = new int[Bins];
        private readonly float[] _rightCosts = new float[Bins];

        public Builder(Aabb[] boxes, int leafSize)
        {
            _boxes = boxes;
            _leafSize = leafSize;
            _centres = new Vector3[boxes.Length];
            for (int i = 0; i < boxes.Length; i++) _centres[i] = boxes[i].Center;
            Order = new int[boxes.Length];
            for (int i = 0; i < Order.Length; i++) Order[i] = i;
        }

        /// <summary>Levels of nodes it takes to bring this many boxes down to leaves by halving them.</summary>
        public int Need(int count)
        {
            int levels = 0;
            for (; count > _leafSize; count = (count + 1) / 2) levels++;
            return levels;
        }

        /// <summary>Makes the node of a range of two boxes or more, and all below it.</summary>
        /// <param name="depth">Levels of nodes left, this one included.</param>
        public int Split(int start, int count, int depth)
        {
            int index = Nodes.Count;
            Nodes.Add(default);
            int left = Divide(start, count, depth - 1, out _);
            var leftBox = BoxOf(start, left);
            var rightBox = BoxOf(start + left, count - left);
            var node = new Node { LeftMin = leftBox.Min, LeftMax = leftBox.Max, RightMin = rightBox.Min, RightMax = rightBox.Max };
            node.Left = Child(start, left, leftBox, depth - 1);
            node.Right = Child(start + left, count - left, rightBox, depth - 1);
            Nodes[index] = node;
            return index;
        }

        private int Child(int start, int count, Aabb box, int depth)
        {
            if (count == 1 || (count <= _leafSize && (depth == 0 || !WorthSplitting(start, count, box)))) return Leaf(start, count);
            return Split(start, count, depth);
        }

        private bool WorthSplitting(int start, int count, Aabb box)
        {
            Divide(start, count, int.MaxValue, out float cost);
            return cost + Area(box) < count * Area(box);
        }

        private Aabb BoxOf(int start, int count)
        {
            var box = Aabb.Empty;
            for (int i = start; i < start + count; i++) box = box.Encapsulate(_boxes[Order[i]]);
            return box;
        }

        private static float Area(Aabb box)
        {
            var s = box.Size;
            return s.X * s.Y + s.Y * s.Z + s.Z * s.X;
        }

        /// <summary>Sorts a range into two parts and returns how many are in the first. <paramref name="below"/> = levels left for each.</summary>
        private int Divide(int start, int count, int below, out float cost)
        {
            var centres = Aabb.Empty;
            for (int i = start; i < start + count; i++) centres = centres.Encapsulate(_centres[Order[i]]);
            var size = centres.Size;
            cost = float.PositiveInfinity;
            int bestAxis = -1, bestBin = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                float scale = Bins / size[axis];
                if (!(size[axis] > 0f) || !float.IsFinite(scale)) continue;
                Array.Fill(_binBoxes, Aabb.Empty);
                Array.Clear(_binCounts);
                for (int i = start; i < start + count; i++)
                {
                    int item = Order[i], bin = BinOf(item, axis, centres.Min[axis], scale);
                    _binCounts[bin]++;
                    _binBoxes[bin] = _binBoxes[bin].Encapsulate(_boxes[item]);
                }
                var box = Aabb.Empty;
                int n = 0;
                for (int bin = Bins - 1; bin > 0; bin--)
                {
                    if (_binCounts[bin] > 0) box = box.Encapsulate(_binBoxes[bin]);
                    n += _binCounts[bin];
                    _rightCosts[bin] = n > 0 ? n * Area(box) : float.PositiveInfinity;
                }
                box = Aabb.Empty;
                n = 0;
                for (int bin = 0; bin < Bins - 1; bin++)
                {
                    if (_binCounts[bin] > 0) box = box.Encapsulate(_binBoxes[bin]);
                    n += _binCounts[bin];
                    float sum = n > 0 ? n * Area(box) + _rightCosts[bin + 1] : float.PositiveInfinity;
                    if (sum < cost) (cost, bestAxis, bestBin) = (sum, axis, bin);
                }
            }

            if (bestAxis >= 0)
            {
                float scale = Bins / size[bestAxis];
                int i = start, j = start + count - 1;
                while (i <= j)
                {
                    if (BinOf(Order[i], bestAxis, centres.Min[bestAxis], scale) <= bestBin) i++;
                    else
                    {
                        (Order[i], Order[j]) = (Order[j], Order[i]);
                        j--;
                    }
                }
                int left = i - start;
                if (Need(Math.Max(left, count - left)) <= below) return left;
            }

            // All in one place, or so lopsided that the tree would get too deep: halves
            int longest = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            var keys = new float[count];
            for (int i = 0; i < count; i++) keys[i] = _centres[Order[start + i]][longest];
            var items = Order.AsSpan(start, count);
            keys.AsSpan().Sort(items);
            return count / 2;

            int BinOf(int item, int axis, float from, float scale) => Math.Min((int)((_centres[item][axis] - from) * scale), Bins - 1);
        }
    }

    // ---- files ---------------------------------------------------------------------------------------

    /// <summary>
    /// Writes how the tree divides the triangles, which is what takes time to find out. The rest follows from the mesh: a tenth
    /// of the size, for the games that ship it.
    /// </summary>
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string temp = $"{file}.{Guid.NewGuid():N}.tmp";   // all of it or nothing, also with two engines at it
        try
        {
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(Nodes.Length);
                writer.Write(_order.Length);
                var links = new int[Nodes.Length * 2];
                for (int i = 0; i < Nodes.Length; i++) (links[i * 2], links[i * 2 + 1]) = (Nodes[i].Left, Nodes[i].Right);
                writer.Write(MemoryMarshal.AsBytes<int>(links));
                writer.Write(MemoryMarshal.AsBytes<int>(_order));
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>The tree of a mesh from its file. Null if there is none, or it is damaged, of another version or another mesh.</summary>
    public static TriangleTree? TryLoad(string file, Mesh mesh)
    {
        int[] links, order;
        try
        {
            if (!File.Exists(file)) return null;
            using var reader = new BinaryReader(File.OpenRead(file));
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version) return null;
            int nodeCount = reader.ReadInt32(), count = reader.ReadInt32();
            if (nodeCount <= 0 || count <= 0 || reader.BaseStream.Length - reader.BaseStream.Position != nodeCount * 8L + count * 4L) return null;
            links = new int[nodeCount * 2];
            order = new int[count];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes<int>(links));
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes<int>(order));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var nodes = new Node[links.Length / 2];
        for (int i = 0; i < nodes.Length; i++) (nodes[i].Left, nodes[i].Right) = (links[i * 2], links[i * 2 + 1]);
        if (!IsSound(nodes, order.Length, MaxDepth)) return null;
        var source = Source.Of(mesh);
        var seen = new bool[source.Count];
        foreach (int triangle in order)
        {
            if ((uint)triangle >= (uint)seen.Length || seen[triangle] || !source.HasSurface(triangle)) return null;
            seen[triangle] = true;
        }

        // The boxes, from the leaves up: what is in a node comes after it
        for (int i = nodes.Length - 1; i >= 0; i--)
        {
            ref var node = ref nodes[i];
            var left = BoxAt(node.Left);
            (node.LeftMin, node.LeftMax) = (left.Min, left.Max);
            var right = order.Length == 1 ? new Aabb(Nowhere, Nowhere) : BoxAt(node.Right);
            (node.RightMin, node.RightMax) = (right.Min, right.Max);
        }
        return Fill(nodes, order, source);

        Aabb BoxAt(int link)
        {
            if (link >= 0) return BoxOf(nodes[link]);
            var (first, count) = LeafOf(link);
            var box = Aabb.Empty;
            for (int i = first; i < first + count; i++) box = box.Encapsulate(source.BoxOf(order[i]));
            return box;
        }
    }

    /// <summary>True if a walk through the nodes stays within bounds and ends: a bad link would hang the GPU.</summary>
    internal static bool IsSound(Node[] nodes, int items, int maxDepth)
    {
        var depth = new int[nodes.Length];
        depth[0] = 1;
        Span<int> links = stackalloc int[2];
        for (int i = 0; i < nodes.Length; i++)
        {
            if (depth[i] == 0 || depth[i] > maxDepth) return false;
            (links[0], links[1]) = (nodes[i].Left, nodes[i].Right);
            foreach (int link in links)
            {
                if (link < 0)
                {
                    var (first, count) = LeafOf(link);
                    if (first + count > items) return false;
                }
                else
                {
                    if (link <= i || link >= nodes.Length || depth[link] != 0) return false;   // each has one parent, before it
                    depth[link] = depth[i] + 1;
                }
            }
        }
        return true;
    }
}
