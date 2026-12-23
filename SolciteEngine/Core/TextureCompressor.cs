using System.Collections.Concurrent;
using System.Security.Cryptography;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using OpenTK.Graphics.OpenGL4;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// SATS (Solcite Advanced Texture System): block compression of image textures, to use a quarter of the video memory.
/// Colour and data maps become BC7, normal maps BC5 (X and Y only, the shader rebuilds Z). A texture is first shown
/// uncompressed; it is encoded once in the background, kept on disk (the user's cache, or the game's own assets) and
/// then swapped in under the same GL handle. Without OpenGL 4.3 (macOS, --gl41) everything stays uncompressed.
/// </summary>
internal static class TextureCompressor
{
    /// <summary>Where a compiled game keeps its compressed textures.</summary>
    public const string GameFolder = "TexCache";

    /// <summary>Textures with a side shorter than this are left alone: nothing to gain.</summary>
    public const int MinSize = 64;

    private const int Version = 1;           // bump when the encoding changes
    private const uint Magic = 0x58455453;   // "STEX"
    private const long MostCached = 2048L * 1024 * 1024;

    public static string UserCache => Path.Combine(ShaderCache.UserDataFolder, "tex-cache");

    private static readonly SemaphoreSlim Encoder = new(1);   // one at a time, on all cores but one
    private static readonly ConcurrentQueue<(Texture texture, Image image)> Ready = new();
    private static int _trimmed;

    /// <summary>The mip levels of one compressed texture.</summary>
    internal sealed record Image(bool Normal, bool Srgb, int Width, int Height, byte[][] Levels);

    public static string FileName(UInt128 key) => key.ToString("x32", null) + ".tex";

    /// <summary>Has a freshly uploaded RGBA8 texture compressed in the background.</summary>
    public static void Queue(Texture texture, byte[] rgba, bool srgb, bool normal = false)
    {
        if (!GraphicsApi.HasGL43 || texture.Width < MinSize || texture.Height < MinSize) return;
        int width = texture.Width, height = texture.Height;
        texture.Compression = Task.Run(async () =>
        {
            try
            {
                return await Prepare(texture, rgba, width, height, srgb && !normal, normal);
            }
            catch (Exception e)
            {
                Log.Warn($"Texture '{texture.Path}' stays uncompressed: {e.Message}");
                return null;
            }
        });
    }

    /// <summary>Puts the textures that are ready on the GPU (call on the GL thread, once a frame).</summary>
    public static void UploadReady()
    {
        for (int i = 0; i < 4 && Ready.TryDequeue(out var next); i++)
            if (!next.texture.IsDisposed) next.texture.SetCompressed(next.image);
    }

    /// <returns>The file the compressed texture is kept in, or null.</returns>
    private static async Task<string?> Prepare(Texture texture, byte[] rgba, int width, int height, bool srgb, bool normal)
    {
        UInt128 key = KeyOf(rgba, width, height, srgb, normal);
        string name = FileName(key);
        string cached = Path.Combine(UserCache, name);
        string shipped = ModelCache.ResolvePath($"{AssetPack.Prefix}{GameFolder}/{name}");

        foreach (string file in new[] { shipped, cached })
            if (TryLoad(file) is { } kept)
            {
                if (file == cached) MeshFieldStore.Touch(cached);
                Ready.Enqueue((texture, kept));
                return file;
            }

        await Encoder.WaitAsync();
        try
        {
            if (texture.IsDisposed) return null;
            var image = TryLoad(cached);   // the same picture may have been encoded while this one waited
            if (image == null)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                image = Encode(rgba, width, height, srgb, normal);
                Log.Info($"Compressed '{Path.GetFileName(texture.Path)}' ({width}x{height}, {(normal ? "BC5" : "BC7")}) in {watch.Elapsed.TotalSeconds:0.0} s.");
            }
            Ready.Enqueue((texture, image));
            try
            {
                Save(cached, image);
                if (Interlocked.Exchange(ref _trimmed, 1) == 0) MeshFieldStore.Trim(UserCache, MostCached, "*.tex");
                return cached;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Compressed textures cannot be kept on disk: {e.Message}");
                return null;
            }
        }
        finally
        {
            Encoder.Release();
        }
    }

    public static UInt128 KeyOf(byte[] rgba, int width, int height, bool srgb, bool normal)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[14];
        BitConverter.TryWriteBytes(header, Version);
        BitConverter.TryWriteBytes(header[4..], width);
        BitConverter.TryWriteBytes(header[8..], height);
        header[12] = srgb ? (byte)1 : (byte)0;
        header[13] = normal ? (byte)1 : (byte)0;
        hash.AppendData(header);
        hash.AppendData(rgba);
        return System.Runtime.InteropServices.MemoryMarshal.Read<UInt128>(hash.GetHashAndReset());
    }

    public static Image Encode(byte[] rgba, int width, int height, bool srgb, bool normal)
    {
        var encoder = new BcEncoder(normal ? CompressionFormat.Bc5 : CompressionFormat.Bc7);
        // Balanced: within 1 dB of BestQuality, which takes five times as long
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.OutputOptions.GenerateMipMaps = false;   // made here: filtered in linear light, normals renormalised
        encoder.Options.IsParallel = true;
        encoder.Options.TaskCount = Math.Max(1, Environment.ProcessorCount - 1);

        var levels = new List<byte[]>();
        for (int w = width, h = height; ; )
        {
            levels.Add(encoder.EncodeToRawBytes(rgba, w, h, BCnEncoder.Encoder.PixelFormat.Rgba32, 0, out _, out _));
            if (w == 1 && h == 1) break;
            rgba = Halve(rgba, w, h, srgb, normal);
            (w, h) = (Math.Max(1, w / 2), Math.Max(1, h / 2));
        }
        return new Image(normal, srgb, width, height, levels.ToArray());
    }

    private static readonly float[] ToLinear = Enumerable.Range(0, 256)
        .Select(i => i <= 10 ? i / 255f / 12.92f : MathF.Pow((i / 255f + 0.055f) / 1.055f, 2.4f)).ToArray();

    private static byte ToByte(float v) => (byte)Math.Clamp(v * 255f + 0.5f, 0f, 255f);

    private static byte ToSrgb(float v) => ToByte(v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f);

    /// <summary>The next mip level (2x2 box filter).</summary>
    private static byte[] Halve(byte[] source, int width, int height, bool srgb, bool normal)
    {
        int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
        var result = new byte[w * h * 4];
        Span<float> sum = stackalloc float[4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            sum.Clear();
            for (int s = 0; s < 4; s++)
            {
                int i = (Math.Min(y * 2 + s / 2, height - 1) * width + Math.Min(x * 2 + s % 2, width - 1)) * 4;
                for (int c = 0; c < 4; c++)
                    sum[c] += (srgb && c < 3 ? ToLinear[source[i + c]] : source[i + c] / 255f) / 4f;
            }
            int o = (y * w + x) * 4;
            if (normal)
            {
                var n = new System.Numerics.Vector3(sum[0], sum[1], sum[2]) * 2f - System.Numerics.Vector3.One;
                if (n.LengthSquared() > 1e-8f) n = System.Numerics.Vector3.Normalize(n);
                (sum[0], sum[1], sum[2]) = (n.X * 0.5f + 0.5f, n.Y * 0.5f + 0.5f, n.Z * 0.5f + 0.5f);
            }
            for (int c = 0; c < 4; c++) result[o + c] = srgb && c < 3 ? ToSrgb(sum[c]) : ToByte(sum[c]);
        }
        return result;
    }

    private static int LevelBytes(int width, int height, int level) =>
        (Math.Max(1, width >> level) + 3) / 4 * ((Math.Max(1, height >> level) + 3) / 4) * 16;

    public static void Save(string file, Image image)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string temp = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(image.Normal);
                writer.Write(image.Srgb);
                writer.Write(image.Width);
                writer.Write(image.Height);
                writer.Write(image.Levels.Length);
                foreach (var level in image.Levels) writer.Write(level);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Reads a file written by <see cref="Save"/>; null if it is not there or is damaged.</summary>
    public static Image? TryLoad(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var reader = new BinaryReader(File.OpenRead(file));
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version) return null;
            bool normal = reader.ReadBoolean(), srgb = reader.ReadBoolean();
            int width = reader.ReadInt32(), height = reader.ReadInt32(), count = reader.ReadInt32();
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || count is < 1 or > 15) return null;
            var levels = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                levels[i] = reader.ReadBytes(LevelBytes(width, height, i));
                if (levels[i].Length != LevelBytes(width, height, i)) return null;
            }
            return reader.BaseStream.Position == reader.BaseStream.Length ? new Image(normal, srgb, width, height, levels) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
