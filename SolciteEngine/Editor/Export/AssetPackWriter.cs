using System.IO.Compression;
using System.Text;
using SolciteEngine.Core;

namespace SolciteEngine.Editor.Export;

/// <summary>Writes <c>Assets.pak</c> (see <see cref="AssetPack"/>) from the generated game's Assets folder.</summary>
public static class AssetPackWriter
{
    /// <summary>What was written.</summary>
    /// <param name="Reused">The pack of the last Compile had the same content, so it was copied instead of compressed again.</param>
    public sealed record Result(int Files, long RawBytes, long PackBytes, bool Reused);

    /// <summary>Brotli settings of the Build window's "Fast" and "Smallest" packs.</summary>
    public static (int Quality, int Window) Settings(AssetPacking packing) => packing == AssetPacking.Small ? (9, 24) : (5, 22);

    /// <summary>Formats a browser or a game already compresses: trying again only wastes time.</summary>
    private static readonly HashSet<string> AlreadyCompressed = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".ogg", ".mp3", ".mp4", ".zip" };

    private const long InMemoryLimit = 512L * 1024 * 1024;

    /// <summary>
    /// Packs every file under <paramref name="assetsRoot"/> as <c>Assets/Game/&lt;relative path&gt;</c> into <paramref name="packFile"/>.
    /// If <paramref name="previousPack"/> (the pack of the last Compile) holds the same content with the same settings it is
    /// copied instead, so pressing Compile again without touching an asset costs almost nothing.
    /// </summary>
    public static Result Write(string assetsRoot, string packFile, int quality, int window, string? previousPack = null)
    {
        var files = Directory.EnumerateFiles(assetsRoot, "*", SearchOption.AllDirectories)
            .Select(f => (full: f, path: AssetPack.Prefix + Path.GetRelativePath(assetsRoot, f).Replace('\\', '/')))
            .OrderBy(f => f.path, StringComparer.Ordinal).ToList();

        // Pass 1: size and checksum of every file give the pack its signature.
        var crcs = new uint[files.Count];
        var lengths = new long[files.Count];
        ulong signature = 14695981039346656037UL;   // FNV-1a
        void Mix(ReadOnlySpan<byte> bytes) { foreach (byte b in bytes) signature = (signature ^ b) * 1099511628211UL; }
        Mix(BitConverter.GetBytes(AssetPack.Version));
        Mix(BitConverter.GetBytes(quality));
        Mix(BitConverter.GetBytes(window));
        var buffer = new byte[1 << 16];
        for (int i = 0; i < files.Count; i++)
        {
            uint crc = 0;
            long length = 0;
            using (var stream = File.OpenRead(files[i].full))
            {
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    crc = Crc32.Update(crc, buffer.AsSpan(0, n));
                    length += n;
                }
            }
            crcs[i] = crc;
            lengths[i] = length;
            Mix(Encoding.UTF8.GetBytes(files[i].path));
            Mix(BitConverter.GetBytes(length));
            Mix(BitConverter.GetBytes(crc));
        }
        long raw = lengths.Sum();

        if (previousPack != null && File.Exists(previousPack) && ReadSignature(previousPack) == signature)
        {
            File.Copy(previousPack, packFile, overwrite: true);
            return new Result(files.Count, raw, new FileInfo(packFile).Length, Reused: true);
        }

        // Pass 2: compress each file on its own and write it.
        var entries = new List<AssetPack.Entry>();
        using (var output = new FileStream(packFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            output.Write(new byte[AssetPack.HeaderSize]);   // filled in at the end
            for (int i = 0; i < files.Count; i++)
            {
                long offset = output.Position;
                long length = lengths[i];
                byte codec = AssetPack.CodecRaw;
                long stored = length;

                bool tryCompress = length is > 0 and <= InMemoryLimit && !AlreadyCompressed.Contains(Path.GetExtension(files[i].full));
                if (tryCompress)
                {
                    byte[] data = File.ReadAllBytes(files[i].full);
                    var target = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
                    if (BrotliEncoder.TryCompress(data, target, out int written, quality, window) && written < data.Length * 0.95)
                    {
                        output.Write(target, 0, written);
                        codec = AssetPack.CodecBrotli;
                        stored = written;
                    }
                    else output.Write(data);
                }
                else
                {
                    using var source = File.OpenRead(files[i].full);
                    source.CopyTo(output);
                }
                entries.Add(new AssetPack.Entry(files[i].path, offset, stored, length, codec, crcs[i]));
            }

            long indexOffset = output.Position;
            using (var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            {
                foreach (var e in entries)
                {
                    w.Write(e.Path);
                    w.Write(e.Offset);
                    w.Write(e.Stored);
                    w.Write(e.Length);
                    w.Write(e.Codec);
                    w.Write(e.Crc);
                }
                output.Position = 0;
                w.Write(AssetPack.Magic);
                w.Write(AssetPack.Version);
                w.Write(signature);
                w.Write(entries.Count);
                w.Write(indexOffset);
            }
        }
        return new Result(files.Count, raw, new FileInfo(packFile).Length, Reused: false);
    }

    /// <summary>The signature in a pack's header, or null if it is not one.</summary>
    public static ulong? ReadSignature(string packFile)
    {
        try
        {
            using var stream = File.OpenRead(packFile);
            using var r = new BinaryReader(stream);
            if (stream.Length < AssetPack.HeaderSize || r.ReadUInt32() != AssetPack.Magic || r.ReadInt32() != AssetPack.Version) return null;
            return r.ReadUInt64();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
