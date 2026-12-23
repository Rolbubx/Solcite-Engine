// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// A big mesh as a hierarchy of small clusters of triangles (the idea behind Unreal's Nanite). Neighbouring clusters are
/// grouped, simplified together with the group's edge locked, and cut into clusters again, level after level. Each
/// frame every cluster decides on its own whether it is drawn, so one mesh can be fine near the camera and coarse far
/// away, without cracks: a whole group switches at once, and its locked edge is the same on both sides.
/// </summary>
internal sealed class ClusterLod
{
    private const int ClusterTriangles = 128, ClusterVertices = 192, GroupSize = 16;   // a group may hold a third more
    private const float Stuck = 0.85f;   // a group left with more of its triangles than this has not been simplified

    /// <summary>The constants a cached build depends on (<see cref="MeshLodCache"/>).</summary>
    internal static void WriteSettings(BinaryWriter writer)
    {
        writer.Write(ClusterTriangles);
        writer.Write(ClusterVertices);
        writer.Write(GroupSize);
        writer.Write(Stuck);
        writer.Write(RootGroup);
    }

    internal struct Cluster
    {
        public int First, Count;                  // range in Indices
        public Vector3 Center, ParentCenter;      // the spheres its error and its parent's are measured at
        public float Radius, ParentRadius;
        public float Error, ParentError;          // mesh units; a cluster nothing replaces has an infinite parent error
        public Vector3 BoundsCenter;              // of its own triangles, for culling
        public float BoundsRadius;
        public Vector3 ConeAxis;                  // the cone that holds its triangles' normals
        public float ConeCutoff;                  // 1 when they face too many ways to say
        public int Group;                         // the clusters simplified together with it, loaded as one (ClusterStreamer)
        public int Finer;                         // the group it was simplified from (-1 = it holds the mesh's own triangles)
        public float LongestEdge;                 // of its triangles, in mesh units
    }

    /// <summary>
    /// How many root clusters, which nothing replaces, make a group: there can be many, and a group's vertices must fit in
    /// 16-bit indices.
    /// </summary>
    private const int RootGroup = 32;

    /// <summary>
    /// Whether every triangle of the cluster turns its back to <paramref name="eye"/> (in mesh units). Only meaningful
    /// where back faces are not drawn anyway.
    /// </summary>
    public static bool FacesAway(in Cluster c, Vector3 eye)
    {
        var to = c.BoundsCenter - eye;
        // A little over the radius: a triangle seen edge on is left to the rasterizer
        return Vector3.Dot(to, c.ConeAxis) >= c.ConeCutoff * to.Length + c.BoundsRadius * 1.01f;
    }

    public required Cluster[] Clusters { get; init; }
    public required uint[] Indices { get; init; }

    /// <summary>
    /// The clusters that make up the mesh when an error of <paramref name="allowed"/> times the distance to
    /// <paramref name="eye"/> (both in mesh units) does not show.
    /// </summary>
    /// <param name="loaded">
    /// The groups there are (null: all of them). Where the finer group is missing, the cluster made from it stays. For the
    /// surface to be whole, a group may only be there when every group its simpler version went into is.
    /// </param>
    public void Select(Vector3 eye, float allowed, List<int> result, Func<int, bool>? loaded = null)
    {
        for (int i = 0; i < Clusters.Length; i++)
        {
            ref readonly var c = ref Clusters[i];
            if (loaded != null && !loaded(c.Group)) continue;
            // Its own error does not show (or there is nothing finer), and its parent's would
            if ((c.Error <= allowed * MathF.Max((eye - c.Center).Length - c.Radius, 0f) ||
                 loaded != null && c.Finer >= 0 && !loaded(c.Finer)) &&
                c.ParentError > allowed * MathF.Max((eye - c.ParentCenter).Length - c.ParentRadius, 0f))
                result.Add(i);
        }
    }

    // ---- building --------------------------------------------------------------------------------

    public static unsafe ClusterLod? Build(Vertex[] vertices, uint[] indices, bool lockBorder)
    {
        // Vertices at one place are one point (UV and normal seams must be locked together)
        var places = new Dictionary<Vector3, int>();
        var point = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            if (!places.TryGetValue(vertices[i].Position, out point[i])) places[vertices[i].Position] = point[i] = places.Count;

        var clusters = new List<Cluster>();
        var geometry = new List<uint[]>();
        int groupCount = 0;
        List<int> Add(uint[] triangles, Vector3? center, float radius, float error, int finer)
        {
            var added = new List<int>();
            foreach (var part in MeshSimplifier.Split(vertices, triangles, ClusterVertices, ClusterTriangles))
            {
                var box = Aabb.Empty;
                foreach (uint i in part) box = box.Encapsulate(vertices[i].Position);
                float own = 0f;
                foreach (uint i in part) own = MathF.Max(own, (vertices[i].Position - box.Center).Length);
                var (axis, cutoff) = MeshSimplifier.Cone(vertices, part);
                float longest = 0f;
                for (int i = 0; i < part.Length; i++)
                    longest = MathF.Max(longest, (vertices[part[i]].Position - vertices[part[i % 3 == 2 ? i - 2 : i + 1]].Position).LengthSquared);
                added.Add(clusters.Count);
                clusters.Add(new Cluster
                {
                    Count = part.Length, BoundsCenter = box.Center, BoundsRadius = own,
                    Center = center ?? box.Center, Radius = center == null ? own : radius, Error = error,
                    ParentError = float.PositiveInfinity, ConeAxis = axis, ConeCutoff = cutoff,
                    Finer = finer, LongestEdge = MathF.Sqrt(longest),
                });
                geometry.Add(part);
            }
            return added;
        }

        // Points where the texture is cut: they must stay when a group is allowed to simplify across seams
        var first = new int[places.Count];
        Array.Fill(first, -1);
        var cut = new bool[places.Count];
        for (int i = 0; i < vertices.Length; i++)
            if (first[point[i]] < 0) first[point[i]] = i;
            else if (vertices[i].UV != vertices[first[point[i]]].UV) cut[point[i]] = true;

        var pending = Add(indices, null, 0f, 0f, -1);
        var uses = new int[places.Count];
        var locked = new byte[vertices.Length];
        var lockedAcross = new byte[vertices.Length];
        while (pending.Count > 1)
        {
            var groups = Partition(vertices, pending, geometry, point, first);

            // Points two groups share stay where they are
            Array.Clear(uses);
            for (int g = 0; g < groups.Count; g++)
                foreach (int c in groups[g])
                    foreach (uint i in geometry[c])
                        if (uses[point[i]] == 0) uses[point[i]] = g + 1;
                        else if (uses[point[i]] != g + 1) uses[point[i]] = -1;
            for (int i = 0; i < vertices.Length; i++)
            {
                locked[i] = (byte)(uses[point[i]] < 0 ? MeshSimplifier.Locked : 0);
                lockedAcross[i] = (byte)(locked[i] | (cut[point[i]] ? MeshSimplifier.Protected : 0));
            }

            var next = new List<int>();
            bool reduced = false;
            // The slow part, and each group on its own: all cores
            var reductions = new (uint[] triangles, float error, int before)[groups.Count];
            Parallel.For(0, groups.Count, g =>
            {
                var merged = groups[g].SelectMany(c => geometry[c]).ToArray();
                int half = merged.Length / 6 * 3;
                var triangles = MeshSimplifier.Reduce(vertices, merged, half, locked, lockBorder, out float error);
                // Hard edges everywhere (flat shading) leave nothing to collapse: let it go across them, and as a last
                // resort drop the small loose pieces
                bool IsStuck() => triangles.Length == 0 || triangles.Length > merged.Length * Stuck;
                if (IsStuck())
                    triangles = MeshSimplifier.Reduce(vertices, merged, half, lockedAcross, lockBorder, out error, MeshSimplifier.Permissive);
                if (IsStuck())
                    triangles = MeshSimplifier.Reduce(vertices, merged, half, lockedAcross, lockBorder, out error,
                        MeshSimplifier.Permissive | MeshSimplifier.Prune);
                reductions[g] = (triangles, error, merged.Length);
            });

            for (int g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                var (simpler, error, before) = reductions[g];
                if (simpler.Length == 0 || simpler.Length > before * Stuck)
                {
                    next.AddRange(group);   // stuck: try again with other neighbours
                    continue;
                }
                reduced = true;

                // The group's sphere holds its children's, and its error is no smaller: what is measured only grows
                // going up, which is what keeps every cluster's decision consistent with its neighbours'. The errors of
                // the levels do not add up (they rarely push the same way; meshoptimizer's clusterlod does the same)
                var box = Aabb.Empty;
                foreach (int c in group) box = box.Encapsulate(clusters[c].Center);
                float radius = 0f, worst = 0f;
                foreach (int c in group)
                {
                    radius = MathF.Max(radius, (clusters[c].Center - box.Center).Length + clusters[c].Radius);
                    worst = MathF.Max(worst, clusters[c].Error);
                }
                error = MathF.Max(error, worst);
                var span = CollectionsMarshal.AsSpan(clusters);
                int id = groupCount++;
                foreach (int c in group)
                    (span[c].ParentCenter, span[c].ParentRadius, span[c].ParentError, span[c].Group) = (box.Center, radius, error, id);
                next.AddRange(Add(simpler, box.Center, radius, error, id));
            }
            pending = next;
            if (!reduced) break;
        }

        var all = new List<uint>();
        var result = clusters.ToArray();
        int roots = 0;
        for (int i = 0; i < result.Length; i++)
        {
            // Numbered last: a group's number is always above that of the finer one its clusters come from
            if (float.IsPositiveInfinity(result[i].ParentError)) result[i].Group = groupCount + roots++ / RootGroup;
            result[i].First = all.Count;
            all.AddRange(geometry[i]);
        }
        return new ClusterLod { Clusters = result, Indices = all.ToArray() };
    }

    /// <summary>Neighbouring clusters in groups of about <see cref="GroupSize"/>, to be simplified together.</summary>
    /// <param name="first">One vertex for each point, which stands for all the vertices there.</param>
    private static List<List<int>> Partition(Vertex[] vertices, List<int> pending, List<uint[]> geometry, int[] point, int[] first)
    {
        var counts = pending.Select(c => (uint)geometry[c].Length).ToArray();
        var indices = pending.SelectMany(c => geometry[c].Select(i => (uint)first[point[i]])).ToArray();
        var ids = MeshSimplifier.Partition(vertices, indices, counts, GroupSize, out int count);
        var groups = Enumerable.Range(0, count).Select(_ => new List<int>()).ToList();
        for (int i = 0; i < pending.Count; i++) groups[(int)ids[i]].Add(pending[i]);
        return groups;
    }
}

/// <summary>The clusters one object draws of one mesh this frame, as index ranges for glMultiDrawElements.</summary>
internal sealed class ClusterCut
{
    private readonly List<int> _selected = new();

    public Ranges All { get; } = new();
    public Ranges InView { get; } = new();

    /// <summary>What a pass draws: <see cref="InView"/> only for the camera's own view, <see cref="All"/> for any other.</summary>
    public Ranges For(bool inViewOnly) => inViewOnly ? InView : All;

    internal sealed class Ranges
    {
        public int[] Counts = Array.Empty<int>();
        public IntPtr[] Offsets = Array.Empty<IntPtr>();
        public int Length, Triangles;
        private long _end;

        public void Clear() => (Length, Triangles, _end) = (0, 0, -1);

        public void Add(long first, int count)
        {
            Triangles += count / 3;
            if (first == _end) Counts[Length - 1] += count;   // next to the last one: one range
            else
            {
                if (Length == Counts.Length)
                {
                    Array.Resize(ref Counts, Math.Max(16, Length * 2));
                    Array.Resize(ref Offsets, Counts.Length);
                }
                Counts[Length] = count;
                Offsets[Length++] = (IntPtr)(first * sizeof(uint));
            }
            _end = first + count;
        }
    }

    /// <param name="first">Where the clusters' indices start in the mesh's index buffer.</param>
    /// <param name="visible">Whether a sphere (mesh space) is in view.</param>
    /// <param name="cones">Leave the clusters that only show their backs out of <see cref="InView"/>.</param>
    public void Update(ClusterLod lod, long first, Vector3 eye, float allowed, Func<Vector3, float, bool> visible,
        bool cones = false)
    {
        _selected.Clear();
        lod.Select(eye, allowed, _selected);
        All.Clear();
        InView.Clear();
        foreach (int i in _selected)
        {
            ref readonly var c = ref lod.Clusters[i];
            All.Add(first + c.First, c.Count);
            if (!(cones && ClusterLod.FacesAway(c, eye)) && visible(c.BoundsCenter, c.BoundsRadius)) InView.Add(first + c.First, c.Count);
        }
    }
}
