// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>A mesh's levels of detail and, for a big one, its cluster hierarchy.</summary>
/// <param name="Key">What they are kept under on disk (<see cref="MeshLodCache"/>); null for a mesh that is not kept.</param>
internal sealed record MeshLevels(MeshLod[] Lods, ClusterLod? Clusters, UInt128? Key);

/// <summary>
/// The levels of detail and clusters of big meshes, kept on disk so that they are built only once: read from the game's
/// own assets or from the user's cache (<c>%LocalAppData%/SolciteEngine/lod-cache</c>, which can be deleted at any time).
/// A file is named after everything its content comes from, the geometry and the build settings, so a changed model or
/// a new way of building never reads an old file: it just looks for another one.
/// </summary>
internal static class MeshLodCache
{
    /// <summary>Where a compiled game keeps the levels of its meshes.</summary>
    public const string GameFolder = "LodCache";

    /// <summary>A mesh with fewer triangles is built faster than it is worth a file.</summary>
    public const int MinTriangles = 5_000;

    /// <summary>
    /// Bump this when the build gives another result for the same mesh and settings: a change in the code of
    /// <see cref="MeshSimplifier"/>, <see cref="FoliageLod"/> or <see cref="ClusterLod"/> (their constants are part of the key
    /// already), or another version of meshoptimizer.
    /// </summary>
    private const int BuildVersion = 2;

    private const uint Magic = 0x444F4C53;   // "SLOD"
    private const int FormatVersion = 2;
    private const long MostCached = 1024L * 1024 * 1024;   // bytes on disk; the files unused for longest go first

    private static int _hits, _built, _trimmed;
    private static bool _warned;

    public static string UserCache => Path.Combine(ShaderCache.UserDataFolder, "lod-cache");

    /// <summary>The folder files are kept in between runs; null = nowhere.</summary>
    public static string? Folder { get; set; } = UserCache;

    /// <summary>Meshes read from a file since the start, and meshes that had to be built and could have been.</summary>
    public static int Hits => Volatile.Read(ref _hits);
    public static int Built => Volatile.Read(ref _built);

    public static string FileName(UInt128 key) => key.ToString("x32", null) + ".lod";

    /// <summary>The name of the levels of one mesh, built one way.</summary>
    public static UInt128 KeyOf(Mesh mesh, bool lockBorder, bool clusters)
    {
        // Binary, not text: a key must not depend on the culture of the machine that writes or reads it
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(BuildVersion);
        MeshSimplifier.WriteSettings(writer);
        FoliageLod.WriteSettings(writer);
        ClusterLod.WriteSettings(writer);
        writer.Write(lockBorder);
        writer.Write(clusters);
        var geometry = mesh.ContentKey;
        writer.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<UInt128>(in geometry)));
        writer.Flush();
        return MemoryMarshal.Read<UInt128>(SHA256.HashData(stream.ToArray()));
    }

    /// <summary>The levels kept under this key for this mesh, or null. A damaged file counts as none.</summary>
    public static MeshLevels? Find(Mesh mesh, UInt128 key, string? folder)
    {
        string name = FileName(key);
        if (TryLoad(ModelCache.ResolvePath($"{AssetPack.Prefix}{GameFolder}/{name}"), mesh, key) is { } shipped)
        {
            Interlocked.Increment(ref _hits);
            return shipped;
        }
        if (folder == null) return null;
        string cached = Path.Combine(folder, name);
        if (TryLoad(cached, mesh, key) is not { } known) return null;
        Interlocked.Increment(ref _hits);
        MeshFieldStore.Touch(cached);
        return known;
    }

    /// <summary>Keeps freshly built levels in the user's cache; failing to only costs the next build.</summary>
    public static void Keep(MeshLevels levels, int vertexCount, string? folder)
    {
        Interlocked.Increment(ref _built);
        if (folder == null || levels.Key is not { } key) return;
        try
        {
            Save(Path.Combine(folder, FileName(key)), key, levels, vertexCount);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!_warned) Log.Warn($"Levels of detail cannot be kept on disk: {e.Message}");
            _warned = true;
        }
        if (Interlocked.Exchange(ref _trimmed, 1) == 0) Task.Run(() => MeshFieldStore.Trim(folder, MostCached, "*.lod"));
    }

    /// <summary>Writes one file: all of it or, when something fails, none of it.</summary>
    public static void Save(string file, UInt128 key, MeshLevels levels, int vertexCount)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string temp = $"{file}.{Guid.NewGuid():N}.tmp";   // two threads may write the same mesh
        try
        {
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write(Vertex.SizeInBytes);
                writer.Write(Unsafe.SizeOf<ClusterLod.Cluster>());
                writer.Write(vertexCount);
                writer.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<UInt128>(in key)));
                writer.Write(levels.Lods.Length);
                foreach (var lod in levels.Lods)
                {
                    writer.Write(lod.Error);
                    Write<uint>(writer, lod.Indices);
                    Write<Vertex>(writer, lod.ExtraVertices);
                    Write<int>(writer, lod.ExtraSources);
                }
                writer.Write(levels.Clusters != null);
                if (levels.Clusters is { } clusters)
                {
                    Write<ClusterLod.Cluster>(writer, clusters.Clusters);
                    Write<uint>(writer, clusters.Indices);
                }
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// Reads a file written by <see cref="Save"/>. Null if it is not there, was written for something else, or is damaged:
    /// every index is checked, as one out of range would be read by the graphics card.
    /// </summary>
    public static MeshLevels? TryLoad(string file, Mesh mesh, UInt128 key)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var reader = new BinaryReader(File.OpenRead(file));
            int vertexCount = mesh.Vertices.Length;
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion || reader.ReadInt32() != Vertex.SizeInBytes ||
                reader.ReadInt32() != Unsafe.SizeOf<ClusterLod.Cluster>() || reader.ReadInt32() != vertexCount) return null;
            var written = reader.ReadBytes(16);
            if (written.Length != 16 || MemoryMarshal.Read<UInt128>(written) != key) return null;

            int count = reader.ReadInt32();
            if (count < 0 || count > 32) return null;
            var lods = new MeshLod[count];
            for (int i = 0; i < count; i++)
            {
                float error = reader.ReadSingle();
                var indices = Read<uint>(reader);
                var extra = Read<Vertex>(reader);
                var sources = Read<int>(reader);
                if (indices.Length % 3 != 0 || !Below(indices, vertexCount + extra.Length)) return null;
                if (sources.Length != 0 && sources.Length != extra.Length) return null;
                foreach (int source in sources)
                    if ((uint)source >= (uint)vertexCount) return null;
                lods[i] = new MeshLod(indices, error) { ExtraVertices = extra, ExtraSources = sources };
            }

            ClusterLod? hierarchy = null;
            if (reader.ReadBoolean())
            {
                var clusters = Read<ClusterLod.Cluster>(reader);
                var indices = Read<uint>(reader);
                if (!Below(indices, vertexCount)) return null;
                foreach (var c in clusters)
                    if (c.First < 0 || c.Count < 0 || c.Count % 3 != 0 || c.First > indices.Length - c.Count ||
                        c.Finer < -1 || c.Group <= c.Finer || c.Group < 0 || c.Group >= clusters.Length) return null;
                hierarchy = new ClusterLod { Clusters = clusters, Indices = indices };
            }
            return reader.BaseStream.Position == reader.BaseStream.Length ? new MeshLevels(lods, hierarchy, key) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;   // EndOfStreamException is an IOException: a file cut short
        }
    }

    private static bool Below(uint[] indices, int count)
    {
        foreach (uint i in indices)
            if (i >= (uint)count) return false;
        return true;
    }

    private static void Write<T>(BinaryWriter writer, ReadOnlySpan<T> values) where T : unmanaged
    {
        writer.Write(values.Length);
        writer.Write(MemoryMarshal.AsBytes(values));
    }

    private static T[] Read<T>(BinaryReader reader) where T : unmanaged
    {
        int length = reader.ReadInt32();
        // Before allocating: a damaged length must not ask for gigabytes
        long left = reader.BaseStream.Length - reader.BaseStream.Position;
        if (length < 0 || length > left / Unsafe.SizeOf<T>()) throw new InvalidDataException("damaged length");
        var values = new T[length];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }
}
