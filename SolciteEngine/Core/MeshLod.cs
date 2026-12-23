using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>One simplified version of a mesh. It mostly reuses the mesh's vertices and has its own triangles.</summary>
/// <param name="Indices">
/// The triangles, as indices into <see cref="Mesh.Vertices"/>; from <c>Vertices.Length</c> up, into
/// <see cref="ExtraVertices"/>.
/// </param>
/// <param name="Error">
/// The distance in the mesh's own units that must look smaller than the allowed pixels for this level to be used.
/// </param>
public sealed record MeshLod(uint[] Indices, float Error)
{
    /// <summary>Vertices only this level has (the enlarged leaves of foliage); empty otherwise.</summary>
    public Vertex[] ExtraVertices { get; init; } = Array.Empty<Vertex>();

    /// <summary>For each extra vertex, the mesh vertex it was made from (it moves with the same bones).</summary>
    internal int[] ExtraSources { get; init; } = Array.Empty<int>();
}

/// <summary>
/// Builds levels of detail with <see href="https://github.com/zeux/meshoptimizer">meshoptimizer</see> (MIT). The native
/// library comes with the Meshoptimizer.NET package, whose C# wrapper has no simplifier, hence the declarations here.
/// </summary>
internal static unsafe class MeshSimplifier
{
    /// <summary>Meshes with fewer triangles than this are cheap enough to draw as they are.</summary>
    public const int MinTriangles = 500;

    private const int MaxLevels = 5;
    private const int MinLodTriangles = 32;
    private const float MaxRelativeError = 0.1f;   // of the mesh's size; the renderer decides when that is small enough
    private const uint LockBorder = 1, Sparse = 2, ErrorAbsolute = 4;
    internal const uint Prune = 8, Permissive = 32;   // drop small loose pieces; collapse across attribute seams
    internal const byte Locked = 1, Protected = 2;    // per vertex: may not move; its seam stays even when permissive

    /// <summary>Meshes with this many triangles or more are also cut into clusters (see <see cref="ClusterLod"/>).</summary>
    public const int MinClusteredTriangles = 50_000;

    private static bool _unavailable;

    /// <summary>The constants a cached build depends on (<see cref="MeshLodCache"/>).</summary>
    internal static void WriteSettings(BinaryWriter writer)
    {
        writer.Write(MinTriangles);
        writer.Write(MaxLevels);
        writer.Write(MinLodTriangles);
        writer.Write(MaxRelativeError);
        writer.Write(MinClusteredTriangles);
    }

    /// <summary>
    /// Levels from finest to coarsest, each about half the triangles of the one before. Empty for a small mesh, one that
    /// cannot be reduced, or where the native library is missing (macOS).
    /// </summary>
    /// <param name="lockBorder">Keep open edges as they are, so neighbouring parts of a model do not crack apart.</param>
    public static MeshLod[] Build(Vertex[] vertices, uint[] indices, bool lockBorder)
    {
        if (indices.Length / 3 < MinTriangles || indices.Length % 3 != 0) return Array.Empty<MeshLod>();
        if (FoliageLod.TryBuild(vertices, indices) is { } foliage) return foliage;
        if (_unavailable) return Array.Empty<MeshLod>();

        // What must survive besides the shape: normal (3), UV (2), tangent (3, ignored), colour (4)
        float* weights = stackalloc float[] { 0.5f, 0.5f, 0.5f, 1f, 1f, 0f, 0f, 0f, 0.5f, 0.5f, 0.5f, 0.5f };
        var levels = new List<MeshLod>();
        var buffer = new uint[indices.Length];
        int previous = indices.Length;
        try
        {
            fixed (Vertex* v = vertices)
            fixed (uint* source = indices)
            fixed (uint* destination = buffer)
            {
                float scale = meshopt_simplifyScale(&v->Position.X, (nuint)vertices.Length, (nuint)Vertex.SizeInBytes);
                for (int level = 1; level <= MaxLevels; level++)
                {
                    int target = (indices.Length >> level) / 3 * 3;
                    if (target < MinLodTriangles * 3) break;

                    float error;
                    // Always from the full mesh, so the error is measured against what is seen up close
                    int count = (int)meshopt_simplifyWithAttributes(destination, source, (nuint)indices.Length,
                        &v->Position.X, (nuint)vertices.Length, (nuint)Vertex.SizeInBytes,
                        &v->Normal.X, (nuint)Vertex.SizeInBytes, weights, 12, null,
                        (nuint)target, MaxRelativeError, lockBorder ? LockBorder : 0, &error);

                    // Not worth a level unless it drops a fifth of the triangles of the one before
                    if (count == 0 || count > previous * 4L / 5) break;
                    meshopt_optimizeVertexCache(destination, destination, (nuint)count, (nuint)vertices.Length);
                    levels.Add(new MeshLod(buffer.AsSpan(0, count).ToArray(), error * scale));
                    previous = count;
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _unavailable = true;
            Log.Warn($"meshoptimizer is not available, models are drawn without levels of detail: {e.Message}");
        }
        return levels.ToArray();
    }

    /// <summary>False once the native library turned out to be missing.</summary>
    public static bool Available => !_unavailable;

    /// <summary>The triangles cut into compact clusters of neighbours.</summary>
    public static List<uint[]> Split(Vertex[] vertices, uint[] indices, int maxVertices, int maxTriangles)
    {
        int bound = (int)meshopt_buildMeshletsBound((nuint)indices.Length, (nuint)maxVertices, (nuint)maxTriangles);
        var meshlets = new Meshlet[bound];
        var meshletVertices = new uint[indices.Length];
        var meshletTriangles = new byte[indices.Length + bound * 3];
        int count;
        fixed (Meshlet* m = meshlets)
        fixed (uint* mv = meshletVertices)
        fixed (byte* mt = meshletTriangles)
        fixed (uint* source = indices)
        fixed (Vertex* v = vertices)
            count = (int)meshopt_buildMeshlets(m, mv, mt, source, (nuint)indices.Length, &v->Position.X,
                (nuint)vertices.Length, (nuint)Vertex.SizeInBytes, (nuint)maxVertices, (nuint)maxTriangles, 0f);

        var clusters = new List<uint[]>(count);
        for (int i = 0; i < count; i++)
        {
            var m = meshlets[i];
            var triangles = new uint[m.TriangleCount * 3];
            for (int k = 0; k < triangles.Length; k++)
                triangles[k] = meshletVertices[m.VertexOffset + meshletTriangles[m.TriangleOffset + k]];
            clusters.Add(triangles);
        }
        return clusters;
    }

    /// <summary>Simplifies a piece of a mesh towards <paramref name="target"/> indices, leaving locked vertices alone.</summary>
    public static uint[] Reduce(Vertex[] vertices, uint[] indices, int target, byte[] locked, bool lockBorder, out float error,
        uint options = 0)
    {
        float* weights = stackalloc float[] { 0.5f, 0.5f, 0.5f, 1f, 1f, 0f, 0f, 0f, 0.5f, 0.5f, 0.5f, 0.5f };
        var result = new uint[indices.Length];
        float relative;
        fixed (uint* source = indices)
        fixed (uint* destination = result)
        fixed (byte* locks = locked)
        fixed (Vertex* v = vertices)
        {
            // The piece's own vertices only: simplifying costs what the piece is big, not the whole mesh (Sparse),
            // and the error comes back in mesh units (ErrorAbsolute)
            int count = (int)meshopt_simplifyWithAttributes(destination, source, (nuint)indices.Length,
                &v->Position.X, (nuint)vertices.Length, (nuint)Vertex.SizeInBytes,
                &v->Normal.X, (nuint)Vertex.SizeInBytes, weights, 12, locks,
                (nuint)target, float.MaxValue, Sparse | ErrorAbsolute | (lockBorder ? LockBorder : 0) | options, &relative);
            error = relative;
            return result.AsSpan(0, count).ToArray();
        }
    }

    /// <summary>Which group of about <paramref name="size"/> neighbours each cluster goes in.</summary>
    /// <param name="indices">The clusters' triangles one after the other, <paramref name="counts"/> indices each.</param>
    public static uint[] Partition(Vertex[] vertices, uint[] indices, uint[] counts, int size, out int partitions)
    {
        var result = new uint[counts.Length];
        fixed (uint* destination = result)
        fixed (uint* source = indices)
        fixed (uint* c = counts)
        fixed (Vertex* v = vertices)
            partitions = (int)meshopt_partitionClusters(destination, source, (nuint)indices.Length, c, (nuint)counts.Length,
                &v->Position.X, (nuint)vertices.Length, (nuint)Vertex.SizeInBytes, (nuint)size);
        return result;
    }

    /// <summary>The cone that holds the normals of a cluster's triangles (see <see cref="ClusterLod.FacesAway"/>).</summary>
    public static (Vector3 Axis, float Cutoff) Cone(Vertex[] vertices, uint[] indices)
    {
        fixed (uint* source = indices)
        fixed (Vertex* v = vertices)
        {
            var b = meshopt_computeClusterBounds(source, (nuint)indices.Length, &v->Position.X, (nuint)vertices.Length,
                (nuint)Vertex.SizeInBytes);
            return (b.ConeAxis, b.ConeCutoff);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public Vector3 Center;
        public float Radius;
        public Vector3 ConeApex, ConeAxis;
        public float ConeCutoff;
        public uint Packed;   // the axis and cutoff again, as bytes
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Meshlet
    {
        public uint VertexOffset, TriangleOffset, VertexCount, TriangleCount;
    }

    private const string Library = "meshoptimizer";

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint meshopt_buildMeshletsBound(nuint indexCount, nuint maxVertices, nuint maxTriangles);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint meshopt_buildMeshlets(Meshlet* meshlets, uint* meshletVertices, byte* meshletTriangles,
        uint* indices, nuint indexCount, float* positions, nuint vertexCount, nuint positionStride, nuint maxVertices,
        nuint maxTriangles, float coneWeight);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint meshopt_simplifyWithAttributes(uint* destination, uint* indices, nuint indexCount,
        float* positions, nuint vertexCount, nuint positionStride, float* attributes, nuint attributeStride,
        float* weights, nuint attributeCount, byte* vertexLock, nuint targetIndexCount, float targetError, uint options,
        float* resultError);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint meshopt_partitionClusters(uint* destination, uint* indices, nuint indexCount,
        uint* clusterIndexCounts, nuint clusterCount, float* positions, nuint vertexCount, nuint positionStride,
        nuint targetPartitionSize);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern Bounds meshopt_computeClusterBounds(uint* indices, nuint indexCount, float* positions,
        nuint vertexCount, nuint positionStride);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern float meshopt_simplifyScale(float* positions, nuint vertexCount, nuint positionStride);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void meshopt_optimizeVertexCache(uint* destination, uint* indices, nuint indexCount, nuint vertexCount);
}
