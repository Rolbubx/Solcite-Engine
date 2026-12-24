using System.Runtime.CompilerServices;
using OpenTK.Mathematics;
using NVec3 = System.Numerics.Vector3;

namespace SolciteEngine.Core;

/// <summary>
/// Bounding-volume hierarchy over triangles in a model's local space. Built once per model (and again after the
/// mesh is edited); queried with a box to find the few triangles near a moving object.
/// </summary>
internal sealed class TriangleBvh
{
    private const int LeafSize = 6;

    private struct Node
    {
        public Vector3 Min, Max;
        public int Left;    // child index (inner) or first triangle slot (leaf)
        public int Right;   // child index (inner) or triangle count (leaf)
        public bool IsLeaf;
    }

    private readonly Vector3[] _vertices;   // 3 per triangle
    private readonly int[] _order;          // triangle indices, grouped by leaf
    private readonly Node[] _nodes;

    public int TriangleCount { get; }

    private TriangleBvh(Vector3[] vertices)
    {
        _vertices = vertices;
        TriangleCount = vertices.Length / 3;
        _order = Enumerable.Range(0, TriangleCount).ToArray();
        var nodes = new List<Node>();
        if (TriangleCount > 0) Build(nodes, 0, TriangleCount);
        _nodes = nodes.ToArray();
    }

    /// <summary>A copy of <paramref name="source"/> whose corners can move (<see cref="Corners"/>, then <see cref="Refit"/>).</summary>
    public TriangleBvh(TriangleBvh source)
    {
        _vertices = (Vector3[])source._vertices.Clone();
        _order = source._order;   // which triangle is in which leaf never changes
        _nodes = (Node[])source._nodes.Clone();
        TriangleCount = source.TriangleCount;
    }

    /// <summary>Three per triangle, in the order of the model's parts and indices.</summary>
    public Vector3[] Corners => _vertices;

    /// <summary>Fits the boxes to corners that moved: far cheaper than a new tree, and as good while neighbours stay neighbours.</summary>
    public void Refit()
    {
        InParallel(_nodes.Length, (from, to) =>
        {
            for (int n = from; n < to; n++)
            {
                ref var node = ref _nodes[n];
                if (!node.IsLeaf) continue;
                NVec3 min = new(float.MaxValue), max = new(float.MinValue);
                for (int i = 0; i < node.Right; i++)
                {
                    int t = _order[node.Left + i] * 3;
                    for (int c = t; c < t + 3; c++)
                    {
                        var at = Fast(ref _vertices[c]);
                        min = NVec3.Min(min, at);
                        max = NVec3.Max(max, at);
                    }
                }
                Fast(ref node.Min) = min;
                Fast(ref node.Max) = max;
            }
        });
        for (int n = _nodes.Length - 1; n >= 0; n--)   // children come after their parent
        {
            ref var node = ref _nodes[n];
            if (node.IsLeaf) continue;
            ref var left = ref _nodes[node.Left];
            ref var right = ref _nodes[node.Right];
            Fast(ref node.Min) = NVec3.Min(Fast(ref left.Min), Fast(ref right.Min));
            Fast(ref node.Max) = NVec3.Max(Fast(ref left.Max), Fast(ref right.Max));
        }
    }

    /// <summary>The same three numbers, as the type the processor can work on at once.</summary>
    internal static ref NVec3 Fast(ref Vector3 v) => ref Unsafe.As<Vector3, NVec3>(ref v);

    /// <summary>Runs <paramref name="work"/> on all of 0..<paramref name="count"/>, cut into ranges for the CPU's cores when there is enough of it.</summary>
    internal static void InParallel(int count, Action<int, int> work)
    {
        const int range = 4096;
        if (count <= range) work(0, count);
        else Parallel.For(0, (count + range - 1) / range, i => work(i * range, Math.Min(count, (i + 1) * range)));
    }

    public static TriangleBvh FromModel(Model model)
    {
        var vertices = new List<Vector3>();
        foreach (var part in model.Parts)
        {
            var mesh = part.Mesh;
            if (mesh.PrimitiveType != OpenTK.Graphics.OpenGL4.PrimitiveType.Triangles) continue;
            var v = mesh.Vertices;
            var idx = mesh.Indices;
            for (int i = 0; i + 2 < idx.Length; i += 3)
            {
                vertices.Add(v[idx[i]].Position);
                vertices.Add(v[idx[i + 1]].Position);
                vertices.Add(v[idx[i + 2]].Position);
            }
        }
        return new TriangleBvh(vertices.ToArray());
    }

    /// <summary>The triangles of a list of corners, three each.</summary>
    public static TriangleBvh FromTriangles(Vector3[] corners) => new(corners);

    /// <summary>The 12 triangles of an axis-aligned box.</summary>
    public static TriangleBvh FromBox(Aabb box)
    {
        var min = box.Min;
        var max = box.Max;
        var c = new Vector3[8];
        for (int i = 0; i < 8; i++)
            c[i] = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);

        int[][] faces =
        {
            new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 }, new[] { 0, 2, 6, 4 },
            new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 },
        };
        var vertices = new List<Vector3>();
        foreach (var f in faces)
        {
            vertices.AddRange(new[] { c[f[0]], c[f[1]], c[f[2]], c[f[0]], c[f[2]], c[f[3]] });
        }
        return new TriangleBvh(vertices.ToArray());
    }

    public (Vector3 a, Vector3 b, Vector3 c) Triangle(int index) =>
        (_vertices[index * 3], _vertices[index * 3 + 1], _vertices[index * 3 + 2]);

    // The tree is at most a few dozen levels deep, and a walk keeps at most one pending node per level
    private const int MaxStack = 128;

    /// <summary>Adds the indices of every triangle whose leaf box overlaps <paramref name="box"/>.</summary>
    public void Query(Aabb box, List<int> result)
    {
        if (_nodes.Length == 0) return;
        Span<int> stack = stackalloc int[MaxStack];
        int count = 0;
        stack[count++] = 0;
        while (count > 0)
        {
            var node = _nodes[stack[--count]];
            if (node.Min.X > box.Max.X || node.Max.X < box.Min.X ||
                node.Min.Y > box.Max.Y || node.Max.Y < box.Min.Y ||
                node.Min.Z > box.Max.Z || node.Max.Z < box.Min.Z) continue;

            if (node.IsLeaf)
            {
                for (int i = 0; i < node.Right; i++) result.Add(_order[node.Left + i]);
            }
            else if (count + 2 <= MaxStack)
            {
                stack[count++] = node.Left;
                stack[count++] = node.Right;
            }
        }
    }

    /// <summary>
    /// The nearest triangle hit by a ray in the model's own space. <paramref name="direction"/> need not be unit length:
    /// <paramref name="distance"/> is measured in multiples of it. Only the boxes the ray crosses are visited, so a model
    /// of millions of triangles costs a few dozen box tests and a handful of triangle tests.
    /// </summary>
    public bool Raycast(Vector3 origin, Vector3 direction, out float distance) => Raycast(origin, direction, out distance, out _);

    /// <summary>The same, and which side was hit: <paramref name="front"/> is true for the one with counter-clockwise corners.</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, out float distance, out bool front)
    {
        distance = float.MaxValue;
        front = true;
        if (_nodes.Length == 0) return false;

        var inverse = new Vector3(
            MathF.Abs(direction.X) > 1e-12f ? 1f / direction.X : float.MaxValue,
            MathF.Abs(direction.Y) > 1e-12f ? 1f / direction.Y : float.MaxValue,
            MathF.Abs(direction.Z) > 1e-12f ? 1f / direction.Z : float.MaxValue);

        bool hit = false;
        int nearest = 0;
        Span<int> stack = stackalloc int[MaxStack];
        int count = 0;
        stack[count++] = 0;
        while (count > 0)
        {
            var node = _nodes[stack[--count]];
            if (!RayHitsBox(origin, inverse, node.Min, node.Max, distance)) continue;

            if (node.IsLeaf)
            {
                for (int i = 0; i < node.Right; i++)
                {
                    int t = _order[node.Left + i];
                    if (Utils.MathUtil.RayTriangle(origin, direction, _vertices[t * 3], _vertices[t * 3 + 1], _vertices[t * 3 + 2], out float d) &&
                        d < distance)
                    {
                        distance = d;
                        hit = true;
                        nearest = t;
                    }
                }
            }
            else if (count + 2 <= MaxStack)
            {
                stack[count++] = node.Left;
                stack[count++] = node.Right;
            }
        }
        if (hit)
        {
            var a = _vertices[nearest * 3];
            front = Vector3.Dot(Vector3.Cross(_vertices[nearest * 3 + 1] - a, _vertices[nearest * 3 + 2] - a), direction) < 0f;
        }
        return hit;
    }

    /// <summary>Distance from <paramref name="p"/> to the closest triangle, or <paramref name="most"/> if none is closer than that.</summary>
    public float Distance(Vector3 p, float most)
    {
        if (_nodes.Length == 0) return most;
        float best = most * most;
        Span<(int Node, float Distance)> stack = stackalloc (int, float)[MaxStack];
        int count = 0;
        stack[count++] = (0, 0f);
        while (count > 0)
        {
            var (index, distance) = stack[--count];
            if (distance >= best) continue;
            var node = _nodes[index];
            if (node.IsLeaf)
            {
                for (int i = 0; i < node.Right; i++)
                {
                    int t = _order[node.Left + i] * 3;
                    best = MathF.Min(best, (p - ClosestPoint(p, _vertices[t], _vertices[t + 1], _vertices[t + 2])).LengthSquared);
                }
                continue;
            }
            if (count + 2 > MaxStack) continue;
            var left = (node.Left, BoxDistance(p, _nodes[node.Left]));
            var right = (node.Right, BoxDistance(p, _nodes[node.Right]));
            bool leftFirst = left.Item2 <= right.Item2;   // the closer one, on top of the stack, shortens the search in the other
            stack[count++] = leftFirst ? right : left;
            stack[count++] = leftFirst ? left : right;
        }
        return MathF.Sqrt(best);

        static float BoxDistance(Vector3 p, in Node node) =>
            (p - Vector3.ComponentMin(Vector3.ComponentMax(p, node.Min), node.Max)).LengthSquared;
    }

    /// <summary>The point of a triangle closest to <paramref name="p"/> (C. Ericson, Real-Time Collision Detection, 5.1.5).</summary>
    private static Vector3 ClosestPoint(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f && d1 > d3) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f && d2 > d6) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f && d4 - d3 + (d5 - d6) > 0f)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        float sum = va + vb + vc;
        return sum > 0f ? a + ab * (vb / sum) + ac * (vc / sum) : a;   // no area at all: any corner
    }

    /// <summary>Slab test: does the ray cross the box closer than <paramref name="maxDistance"/>?</summary>
    private static bool RayHitsBox(Vector3 origin, Vector3 inverse, Vector3 min, Vector3 max, float maxDistance)
    {
        float t1 = (min.X - origin.X) * inverse.X, t2 = (max.X - origin.X) * inverse.X;
        float near = MathF.Min(t1, t2), far = MathF.Max(t1, t2);
        t1 = (min.Y - origin.Y) * inverse.Y; t2 = (max.Y - origin.Y) * inverse.Y;
        near = MathF.Max(near, MathF.Min(t1, t2)); far = MathF.Min(far, MathF.Max(t1, t2));
        t1 = (min.Z - origin.Z) * inverse.Z; t2 = (max.Z - origin.Z) * inverse.Z;
        near = MathF.Max(near, MathF.Min(t1, t2)); far = MathF.Min(far, MathF.Max(t1, t2));
        return far >= MathF.Max(near, 0f) && near < maxDistance;
    }

    private int Build(List<Node> nodes, int start, int count)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var centroidMin = new Vector3(float.MaxValue);
        var centroidMax = new Vector3(float.MinValue);
        for (int i = start; i < start + count; i++)
        {
            int t = _order[i];
            var a = _vertices[t * 3];
            var b = _vertices[t * 3 + 1];
            var c = _vertices[t * 3 + 2];
            min = Vector3.ComponentMin(min, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
            max = Vector3.ComponentMax(max, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
            var centroid = (a + b + c) / 3f;
            centroidMin = Vector3.ComponentMin(centroidMin, centroid);
            centroidMax = Vector3.ComponentMax(centroidMax, centroid);
        }

        int nodeIndex = nodes.Count;
        nodes.Add(new Node { Min = min, Max = max });

        var extent = centroidMax - centroidMin;
        if (count <= LeafSize || extent.LengthSquared < 1e-12f)
        {
            nodes[nodeIndex] = new Node { Min = min, Max = max, Left = start, Right = count, IsLeaf = true };
            return nodeIndex;
        }

        // Split at the median centroid along the longest axis.
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        var keys = new float[count];
        var slice = new int[count];
        for (int i = 0; i < count; i++)
        {
            int t = _order[start + i];
            keys[i] = ((_vertices[t * 3] + _vertices[t * 3 + 1] + _vertices[t * 3 + 2]) / 3f)[axis];
            slice[i] = t;
        }
        Array.Sort(keys, slice);
        Array.Copy(slice, 0, _order, start, count);

        int half = count / 2;
        int left = Build(nodes, start, half);
        int right = Build(nodes, start + half, count - half);
        nodes[nodeIndex] = new Node { Min = min, Max = max, Left = left, Right = right, IsLeaf = false };
        return nodeIndex;
    }
}
