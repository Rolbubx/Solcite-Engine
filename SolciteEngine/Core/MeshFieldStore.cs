// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Collections.Concurrent;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// The distance fields of the meshes in use. One is asked for with <see cref="Get"/>, which never waits: background threads
/// read it from the game's own assets or from the user's cache, or else measure the mesh and keep the result there
/// (<c>%LocalAppData%/SolciteEngine/distance-fields</c>, which can be deleted at any time). Meshes with the same geometry share one.
/// </summary>
internal sealed class MeshFieldStore : IDisposable
{
    /// <summary>Where a compiled game keeps the fields of its meshes.</summary>
    public const string GameFolder = "DistanceFields";

    private const long MostCached = 512L * 1024 * 1024;   // bytes on disk; the files unused for longest go first

    private sealed class Entry
    {
        public MeshDistanceField? Field;
        public volatile bool Done;
    }

    private readonly ConcurrentDictionary<UInt128, Entry> _entries = new();
    private readonly BlockingCollection<(Mesh Mesh, UInt128 Key, Entry Entry)> _queue = new();
    private readonly string? _cache;
    private readonly int _threads;
    private int _pending, _built;
    private bool _started, _warned;
    private volatile bool _disposed;

    /// <param name="cache">The folder the fields are kept in between runs; null = nowhere.</param>
    public MeshFieldStore(string? cache)
    {
        _cache = cache;
        _threads = Math.Clamp(Environment.ProcessorCount / 4, 1, 3);
    }

    public static string UserCache => Path.Combine(ShaderCache.UserDataFolder, "distance-fields");

    public static string FileName(UInt128 key) => key.ToString("x32", null) + ".sdf";

    /// <summary>Fields still being read or measured.</summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Meshes measured since the start: those found in no file.</summary>
    public int Built => Volatile.Read(ref _built);

    /// <summary>
    /// The field of a mesh. False while it is on its way; true with a null <paramref name="field"/> if it cannot have one.
    /// </summary>
    public bool Get(Mesh mesh, out MeshDistanceField? field)
    {
        field = null;
        if (!MeshDistanceField.Suits(mesh)) return true;
        var key = mesh.GeometryKey;
        if (!_entries.TryGetValue(key, out var entry))
        {
            entry = _entries[key] = new Entry();
            Interlocked.Increment(ref _pending);
            _queue.Add((mesh, key, entry));
            Start();
        }
        if (!entry.Done) return false;
        field = entry.Field;
        return true;
    }

    /// <summary>The field of a mesh at once, for tools: read or measured on this thread.</summary>
    public MeshDistanceField? GetNow(Mesh mesh)
    {
        if (!MeshDistanceField.Suits(mesh)) return null;
        var key = mesh.ContentKey;
        if (_entries.TryGetValue(key, out var entry) && entry.Done) return entry.Field;
        return ReadOrBuild(mesh, key, keep: true);
    }

    /// <summary>Drops the fields whose keys are not in <paramref name="used"/>.</summary>
    public void KeepOnly(IReadOnlySet<UInt128> used)
    {
        foreach (var (key, entry) in _entries)
            if (entry.Done && !used.Contains(key)) _entries.TryRemove(key, out _);
    }

    /// <summary>Waits until nothing is on its way (films, screenshots, tests).</summary>
    public void Wait()
    {
        while (Pending > 0) Thread.Sleep(1);
    }

    private void Start()
    {
        if (_started) return;
        _started = true;
        if (_cache is { } folder) Task.Run(() => Trim(folder));
        for (int i = 0; i < _threads; i++)
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Distance fields" }.Start();
    }

    private void Work()
    {
        foreach (var (mesh, key, entry) in _queue.GetConsumingEnumerable())
        {
            if (_disposed) return;
            try
            {
                entry.Field = ReadOrBuild(mesh, key, keep: !mesh.Edited);   // an edited mesh has a key of its own, no use tomorrow
            }
            catch (Exception e)   // a mesh with odd data costs its own field, not the thread
            {
                Log.Warn($"No distance field for '{mesh.Origin ?? "a mesh"}': {e.Message}");
            }
            entry.Done = true;
            Interlocked.Decrement(ref _pending);
        }
    }

    private MeshDistanceField? ReadOrBuild(Mesh mesh, UInt128 key, bool keep)
    {
        string name = FileName(key);
        string? cached = _cache != null ? Path.Combine(_cache, name) : null;
        if (keep)
        {
            if (MeshDistanceField.TryLoad(ModelCache.ResolvePath($"{AssetPack.Prefix}{GameFolder}/{name}")) is { } shipped) return shipped;
            if (cached != null && MeshDistanceField.TryLoad(cached) is { } known)
            {
                Touch(cached);
                return known;
            }
        }
        var field = MeshDistanceField.Build(mesh);
        Interlocked.Increment(ref _built);
        if (keep && cached != null && field != null) Keep(field, cached);
        return field;
    }

    private void Keep(MeshDistanceField field, string file)
    {
        try
        {
            field.Save(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!_warned) Log.Warn($"Distance fields cannot be kept on disk: {e.Message}");
            _warned = true;
        }
    }

    internal static void Touch(string file)
    {
        try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only matters to Trim */ }
    }

    /// <summary>Keeps a cache folder within bounds by deleting the files that were not used for longest.</summary>
    public static void Trim(string folder, long most = MostCached, string pattern = "*.sdf")
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            long total = 0;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc))
                if ((total += file.Length) > most) file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
    }

    public void Dispose()
    {
        _disposed = true;
        _queue.CompleteAdding();
    }
}
