// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// A vertex as the streaming pool holds it: 40 bytes instead of <see cref="Vertex"/>'s 60. Positions and UVs are exact, or
/// cracks would open; the rest is far finer than what shows.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PackedVertex
{
    public Vector3 Position;
    public short NormalX, NormalY, NormalZ, TangentX, TangentY, TangentZ;
    public Vector2 UV;
    public ushort R, G, B, A;

    public static readonly int SizeInBytes = Unsafe.SizeOf<PackedVertex>();

    public static PackedVertex From(in Vertex v)
    {
        var n = Unit(v.Normal);
        var t = Unit(v.Tangent);
        return new PackedVertex
        {
            Position = v.Position, UV = v.UV,
            NormalX = Signed(n.X), NormalY = Signed(n.Y), NormalZ = Signed(n.Z),
            TangentX = Signed(t.X), TangentY = Signed(t.Y), TangentZ = Signed(t.Z),
            R = Share(v.Color.X), G = Share(v.Color.Y), B = Share(v.Color.Z), A = Share(v.Color.W),
        };

        // The shaders only use their direction
        static Vector3 Unit(Vector3 v) => v.LengthSquared > 0f ? v.Normalized() : v;
        static short Signed(float f) => (short)MathF.Round(Math.Clamp(f, -1f, 1f) * 32767f);
        static ushort Share(float f) => (ushort)MathF.Round(Math.Clamp(f, 0f, 1f) * 65535f);
    }

    /// <summary>Whether the vertex loses nothing that shows: a colour brighter than white would.</summary>
    public static bool Fits(in Vertex v) =>
        v.Color is { X: >= 0f and <= 1f, Y: >= 0f and <= 1f, Z: >= 0f and <= 1f, W: >= 0f and <= 1f };
}

/// <summary>
/// The groups of clusters of one mesh, and which of them are in video memory (<see cref="ClusterStreamer"/>). A group is
/// only there when every coarser group its simpler version went into is: that is what keeps every cut whole.
/// </summary>
internal sealed class StreamedMesh : IDisposable
{
    internal enum GroupState { Missing, Building, Loaded }

    internal sealed class Group
    {
        public int[] Clusters = Array.Empty<int>();
        public int[] Parents = Array.Empty<int>();   // the coarser groups its simpler version went into
        public int IndexCount;
        public bool Root;                            // nothing replaces it: always loaded

        public GroupState State;
        public int Address = -1, Units;              // in the pool
        public int LoadedFiner;                      // loaded groups that have this one among their parents
        public long LastUsed;
    }

    public Mesh Mesh { get; }
    public ClusterLod Lod { get; }
    public Group[] Groups { get; }

    /// <summary>Where each cluster's indices start within its group's.</summary>
    public int[] FirstInGroup { get; }

    /// <summary>The clusters as cluster_cull.comp reads them.</summary>
    public int ClusterBuffer { get; set; }

    /// <summary>Where the groups start in the streamer's tables.</summary>
    public int FirstGroup { get; set; } = -1;

    /// <summary>When it joined: what the GPU asked for before that was not about this mesh.</summary>
    public long Since { get; set; }

    public ClusterStreamer Streamer { get; }

    /// <summary>Volatile: read by the threads that build groups.</summary>
    public bool Disposed => Volatile.Read(ref _disposed);
    private bool _disposed;

    public StreamedMesh(ClusterStreamer streamer, Mesh mesh)
    {
        Streamer = streamer;
        Mesh = mesh;
        Lod = mesh.Clusters!;
        (Groups, FirstInGroup) = GroupsOf(Lod);
    }

    internal static (Group[] Groups, int[] FirstInGroup) GroupsOf(ClusterLod lod)
    {
        int count = 0;
        foreach (var c in lod.Clusters) count = Math.Max(count, c.Group + 1);
        var members = new List<int>[count];
        var parents = new HashSet<int>[count];
        for (int g = 0; g < count; g++) (members[g], parents[g]) = (new(), new());

        var groups = new Group[count];
        for (int g = 0; g < count; g++) groups[g] = new Group();
        var first = new int[lod.Clusters.Length];
        for (int i = 0; i < first.Length; i++)
        {
            ref readonly var c = ref lod.Clusters[i];
            var group = groups[c.Group];
            members[c.Group].Add(i);
            first[i] = group.IndexCount;
            group.IndexCount += c.Count;
            group.Root |= float.IsPositiveInfinity(c.ParentError);
            if (c.Finer >= 0) parents[c.Finer].Add(c.Group);
        }
        for (int g = 0; g < count; g++) (groups[g].Clusters, groups[g].Parents) = (members[g].ToArray(), parents[g].ToArray());
        return (groups, first);
    }

    /// <summary>Whole vertices the indices of a group take: they come first, and its vertices right behind.</summary>
    public static int IndexUnits(int indexCount) =>
        (indexCount * sizeof(ushort) + PackedVertex.SizeInBytes - 1) / PackedVertex.SizeInBytes;

    /// <summary>
    /// What the pool holds for a group: 16-bit indices, then the vertices they are of, each once. Null if there are too
    /// many vertices. Any thread may run it.
    /// </summary>
    public static byte[]? Build(ClusterLod lod, Vertex[] vertices, Group group)
    {
        var places = new Dictionary<uint, ushort>();
        var indices = new ushort[group.IndexCount];
        var own = new List<PackedVertex>();
        int n = 0;
        foreach (int cluster in group.Clusters)
        {
            ref readonly var c = ref lod.Clusters[cluster];
            for (int i = c.First; i < c.First + c.Count; i++)
            {
                uint v = lod.Indices[i];
                if (!places.TryGetValue(v, out ushort place))
                {
                    if (own.Count > ushort.MaxValue) return null;
                    places.Add(v, place = (ushort)own.Count);
                    own.Add(PackedVertex.From(vertices[v]));
                }
                indices[n++] = place;
            }
        }
        int start = IndexUnits(group.IndexCount) * PackedVertex.SizeInBytes;
        var data = new byte[start + own.Count * PackedVertex.SizeInBytes];
        MemoryMarshal.AsBytes(indices.AsSpan()).CopyTo(data);
        MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(own)).CopyTo(data.AsSpan(start));
        return data;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Volatile.Write(ref _disposed, true);
        Streamer.Forget(this);
    }
}
