using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// A game's assets in one compressed file (<c>Assets.pak</c>, written by the editor's Compile when the Build window asks for
/// it). Every entry is compressed on its own, so one can be read without touching the others: that is what makes the
/// streaming work. <see cref="Extract"/> decompresses an entry the first time something asks for it (a model comes with
/// the textures and files next to it) into a cache folder, and <see cref="StartPrefetch"/> does the rest in the background.
/// The cache is keyed by the pack's signature, so a later run finds everything already there and a new version of the
/// game starts a new cache (and removes the old one).
/// </summary>
/// <remarks>
/// File layout (little endian): header (magic "SPAK", version, signature, entry count, index offset), the entries' data,
/// then the index (path, offset, stored size, size, codec, CRC32 per entry). Paths are the ones the game loads with
/// (<c>Assets/Game/...</c>).
/// </remarks>
public sealed class AssetPack : IDisposable
{
    public const string FileName = "Assets.pak";
    public const string Prefix = "Assets/Game/";
    public const uint Magic = 0x4B415053;   // "SPAK"
    public const int Version = 1;
    public const int HeaderSize = 4 + 4 + 8 + 4 + 8;

    public const byte CodecRaw = 0;
    public const byte CodecBrotli = 1;

    /// <summary>One file of the pack: where its bytes are, how they are stored, and their CRC32 once unpacked.</summary>
    public readonly record struct Entry(string Path, long Offset, long Stored, long Length, byte Codec, uint Crc);

    private readonly SafeFileHandle _file;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Entry>> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<string?>> _unpacked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Thread> _workers = new();
    private int _prefetched;
    private volatile bool _stop;

    private AssetPack(SafeFileHandle file, ulong signature, string cacheFolder)
    {
        _file = file;
        Signature = signature;
        CacheFolder = cacheFolder;
    }

    /// <summary>Identifies this exact content (the cache folder is named after it).</summary>
    public ulong Signature { get; }

    /// <summary>Where entries are unpacked to.</summary>
    public string CacheFolder { get; }

    public int Count => _entries.Count;
    public IEnumerable<Entry> Entries => _entries.Values;

    /// <summary>Total size of the files once unpacked, in bytes.</summary>
    public long TotalLength { get; private set; }

    /// <summary>How many entries the background prefetch has unpacked so far.</summary>
    public int PrefetchedCount => Volatile.Read(ref _prefetched);

    /// <summary>True while the background prefetch still has work.</summary>
    public bool IsPrefetching => _workers.Any(t => t.IsAlive);

    /// <summary>
    /// Opens <paramref name="file"/> and sets its cache up under <paramref name="cacheRoot"/>, in a folder named
    /// <c>&lt;cacheName&gt;-&lt;signature&gt;</c> (other folders called <c>&lt;cacheName&gt;-*</c> are old versions and are deleted).
    /// Returns null if it is not a readable pack.
    /// </summary>
    public static AssetPack? Open(string file, string cacheRoot, string cacheName)
    {
        SafeFileHandle? handle = null;
        try
        {
            handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
            long fileLength = RandomAccess.GetLength(handle);
            var header = new byte[HeaderSize];
            if (fileLength < HeaderSize || RandomAccess.Read(handle, header, 0) != HeaderSize) throw new InvalidDataException("too short");
            using (var h = new BinaryReader(new MemoryStream(header)))
            {
                if (h.ReadUInt32() != Magic) throw new InvalidDataException("not an asset pack");
                int version = h.ReadInt32();
                if (version != Version) throw new InvalidDataException($"pack version {version}, expected {Version}");
                ulong signature = h.ReadUInt64();
                int count = h.ReadInt32();
                long indexOffset = h.ReadInt64();
                if (count < 0 || indexOffset < HeaderSize || indexOffset > fileLength) throw new InvalidDataException("damaged header");

                var index = new byte[fileLength - indexOffset];
                int read = 0;
                while (read < index.Length)
                {
                    int n = RandomAccess.Read(handle, index.AsSpan(read), indexOffset + read);
                    if (n <= 0) throw new InvalidDataException("index cut short");
                    read += n;
                }

                string folder = Path.Combine(cacheRoot, $"{cacheName}-{signature:x16}");
                var pack = new AssetPack(handle, signature, folder);
                using var r = new BinaryReader(new MemoryStream(index), Encoding.UTF8);
                for (int i = 0; i < count; i++)
                {
                    var entry = new Entry(r.ReadString(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadByte(), r.ReadUInt32());
                    if (entry.Offset < HeaderSize || entry.Offset + entry.Stored > indexOffset) throw new InvalidDataException($"damaged entry '{entry.Path}'");
                    pack._entries[entry.Path] = entry;
                    pack.TotalLength += entry.Length;
                    string? group = GroupOf(entry.Path);
                    if (group != null)
                    {
                        if (!pack._groups.TryGetValue(group, out var list)) pack._groups[group] = list = new List<Entry>();
                        list.Add(entry);
                    }
                }
                pack.RemoveOldCaches(cacheRoot, cacheName);
                return pack;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
        {
            handle?.Dispose();
            Log.Warn($"Cannot use the asset pack '{file}': {e.Message}");
            return null;
        }
    }

    /// <summary>Paths in the pack use '/', start without './' and are compared without case.</summary>
    public static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path;
    }

    /// <summary>True if the pack has this file (a path like <c>Assets/Game/Textures/crate.png</c>).</summary>
    public bool Contains(string path) => _entries.ContainsKey(Normalize(path));

    /// <summary>Models and the files they need (textures, .bin, .mtl) are unpacked together: Assimp finds them by their names.</summary>
    private static string? GroupOf(string path)
    {
        const string models = Prefix + "Models/";
        if (!path.StartsWith(models, StringComparison.OrdinalIgnoreCase)) return null;
        int slash = path.IndexOf('/', models.Length);
        return slash < 0 ? null : path[..(slash + 1)];
    }

    /// <summary>
    /// Unpacks the file (and, for a model, its folder) if that was not done yet and returns where it is on disk;
    /// null if the pack does not have it or it is damaged. Safe to call from several threads.
    /// </summary>
    public string? Extract(string path)
    {
        path = Normalize(path);
        if (!_entries.TryGetValue(path, out var entry)) return null;
        string? group = GroupOf(entry.Path);
        if (group != null && _groups.TryGetValue(group, out var members))
            foreach (var member in members)
                if (!string.Equals(member.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) ExtractOne(member);
        return ExtractOne(entry);
    }

    private string? ExtractOne(Entry entry) =>
        _unpacked.GetOrAdd(entry.Path, _ => new Lazy<string?>(() => Unpack(entry), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private string? Unpack(Entry entry)
    {
        string target = System.IO.Path.Combine(CacheFolder, entry.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        try
        {
            if (File.Exists(target) && new FileInfo(target).Length == entry.Length) return target;   // unpacked by an earlier run

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            string temp = target + "." + Environment.CurrentManagedThreadId + ".tmp";
            if (entry.Codec == CodecRaw && entry.Length > int.MaxValue / 2)
            {
                CopyRaw(entry, temp);   // a huge stored file goes through in blocks
            }
            else
            {
                var stored = new byte[entry.Stored];
                ReadExactly(entry.Offset, stored);
                byte[] data = stored;
                if (entry.Codec == CodecBrotli)
                {
                    data = new byte[entry.Length];
                    if (!System.IO.Compression.BrotliDecoder.TryDecompress(stored, data, out int written) || written != entry.Length)
                        throw new InvalidDataException("cannot decompress");
                }
                if (Crc32.Compute(data) != entry.Crc) throw new InvalidDataException("checksum mismatch");
                File.WriteAllBytes(temp, data);
            }
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warn($"Asset pack: cannot unpack '{entry.Path}': {e.Message}");
            return null;
        }
    }

    private void CopyRaw(Entry entry, string temp)
    {
        using var output = File.Create(temp);
        var buffer = new byte[1 << 20];
        for (long done = 0; done < entry.Length;)
        {
            int n = (int)Math.Min(buffer.Length, entry.Length - done);
            ReadExactly(entry.Offset + done, buffer.AsSpan(0, n));
            output.Write(buffer, 0, n);
            done += n;
        }
    }

    private void ReadExactly(long offset, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = RandomAccess.Read(_file, buffer[read..], offset + read);
            if (n <= 0) throw new EndOfStreamException("the pack is cut short");
            read += n;
        }
    }

    /// <summary>Unpacks everything that is still packed on background threads (low priority), so later loads find the files ready.</summary>
    public void StartPrefetch(int threads = 0)
    {
        if (_workers.Count > 0) return;
        if (threads <= 0) threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        var queue = new ConcurrentQueue<Entry>(_entries.Values.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase));
        for (int i = 0; i < threads; i++)
        {
            var worker = new Thread(() =>
            {
                while (!_stop && queue.TryDequeue(out var entry))
                {
                    ExtractOne(entry);
                    Interlocked.Increment(ref _prefetched);
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "AssetPack prefetch" };
            _workers.Add(worker);
            worker.Start();
        }
    }

    private void RemoveOldCaches(string cacheRoot, string cacheName)
    {
        try
        {
            if (!Directory.Exists(cacheRoot)) return;
            foreach (var dir in Directory.GetDirectories(cacheRoot, cacheName + "-*"))
                if (!string.Equals(System.IO.Path.GetFullPath(dir), System.IO.Path.GetFullPath(CacheFolder), StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // an old cache that is in use stays until next time
        }
    }

    public void Dispose()
    {
        _stop = true;
        foreach (var worker in _workers) worker.Join(2000);
        _file.Dispose();
    }
}

/// <summary>CRC32 (the zip one), to notice a damaged pack.</summary>
public static class Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>Continues a checksum over more bytes (start with <c>0</c>).</summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Update(0, data);
}
