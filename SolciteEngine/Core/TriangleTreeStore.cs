// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Collections.Concurrent;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Makes the <see cref="TriangleTree"/>s of meshes on background threads. Those of big meshes come with a compiled game, or are
/// kept on disk (<c>%LocalAppData%/SolciteEngine/triangle-trees</c>, which can be deleted at any time).
/// </summary>
internal sealed class TriangleTreeStore : IDisposable
{
    /// <summary>Where a compiled game keeps the trees of its meshes.</summary>
    public const string GameFolder = "TriangleTrees";

    /// <summary>A mesh with fewer triangles is built faster than it is worth a file.</summary>
    public const int MinKept = 5_000;

    private const string Pattern = "*.tree";
    private const long MostCached = 1024L * 1024 * 1024;   // bytes on disk; the files unused for longest go first

    private sealed class Entry
    {
        public TriangleTree? Tree;
        public volatile bool Done;
    }

    private readonly Dictionary<UInt128, Entry> _entries = new();
    private readonly BlockingCollection<(Mesh Mesh, UInt128 Key, Entry Entry)> _queue = new();
    private readonly string? _cache;
    private int _pending, _built;
    private bool _started, _warned;
    private volatile bool _disposed;

    /// <param name="cache">The folder trees are kept in between runs; null = nowhere.</param>
    public TriangleTreeStore(string? cache) => _cache = cache;

    public static string UserCache => Path.Combine(ShaderCache.UserDataFolder, "triangle-trees");

    /// <summary>Trees still being read or built.</summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Trees built since the start: those found in no file.</summary>
    public int Built => Volatile.Read(ref _built);

    /// <summary>
    /// Hands over the tree of a mesh; the store does not keep it. False while it is on its way; true with a null
    /// <paramref name="tree"/> if the mesh cannot have one.
    /// </summary>
    public bool Take(Mesh mesh, UInt128 key, bool wait, out TriangleTree? tree)
    {
        tree = null;
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = _entries[key] = new Entry();
            Interlocked.Increment(ref _pending);
            _queue.Add((mesh, key, entry));
            Start();
        }
        while (wait && !entry.Done) Thread.Sleep(1);
        if (!entry.Done) return false;
        tree = entry.Tree;
        _entries.Remove(key);
        return true;
    }

    private void Start()
    {
        if (_started) return;
        _started = true;
        if (_cache is { } folder) Task.Run(() => MeshFieldStore.Trim(folder, MostCached, Pattern));
        for (int i = Math.Clamp(Environment.ProcessorCount / 4, 1, 3); i > 0; i--)
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Triangle trees" }.Start();
    }

    private void Work()
    {
        foreach (var (mesh, key, entry) in _queue.GetConsumingEnumerable())
        {
            if (_disposed) return;
            try
            {
                entry.Tree = ReadOrBuild(mesh, key, keep: !mesh.Edited);   // an edited mesh has a key of its own, no use tomorrow
            }
            catch (Exception e)   // a mesh with odd data costs its own tree, not the thread
            {
                Log.Warn($"No triangles for rays from '{mesh.Origin ?? "a mesh"}': {e.Message}");
            }
            entry.Done = true;
            Interlocked.Decrement(ref _pending);
        }
    }

    /// <summary>The same mesh with and without simplified versions can differ in what rays meet: the number tells them apart.</summary>
    public static string FileName(UInt128 key, int triangles) => $"{key.ToString("x32", null)}-{triangles}.tree";

    /// <summary>The tree of a mesh at once, for tools, and the name of its file. Null if it is not worth one.</summary>
    public (string Name, TriangleTree Tree)? GetNow(Mesh mesh)
    {
        int triangles = TriangleTree.CountOf(mesh);
        if (triangles < MinKept || !TriangleTree.Suits(mesh)) return null;
        var key = mesh.ContentKey;
        return ReadOrBuild(mesh, key, keep: true) is { } tree ? (FileName(key, triangles), tree) : null;
    }

    private TriangleTree? ReadOrBuild(Mesh mesh, UInt128 key, bool keep)
    {
        int triangles = TriangleTree.CountOf(mesh);
        string? file = null;
        if (keep && triangles >= MinKept)
        {
            string name = FileName(key, triangles);
            if (TriangleTree.TryLoad(ModelCache.ResolvePath($"{AssetPack.Prefix}{GameFolder}/{name}"), mesh) is { } shipped) return shipped;
            file = _cache != null ? Path.Combine(_cache, name) : null;
            if (file != null && TriangleTree.TryLoad(file, mesh) is { } known)
            {
                MeshFieldStore.Touch(file);
                return known;
            }
        }
        var tree = TriangleTree.Build(mesh);
        Interlocked.Increment(ref _built);
        if (file == null || tree == null) return tree;
        try
        {
            tree.Save(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!_warned) Log.Warn($"Triangle trees cannot be kept on disk: {e.Message}");
            _warned = true;
        }
        return tree;
    }

    public void Dispose()
    {
        _disposed = true;
        _queue.CompleteAdding();
    }
}
