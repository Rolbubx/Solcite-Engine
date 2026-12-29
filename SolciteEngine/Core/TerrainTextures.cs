using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The pixels of the terrain layers: the engine's own textures, made from noise that tiles without a seam, or an image
/// file. Kept in memory with their average colour.
/// </summary>
internal static class TerrainTextures
{
    public const string Builtin = "builtin:";
    private const int BuiltinSize = 512;

    internal sealed record Image(byte[] Rgba, int Width, int Height, Vector3 Average);

    private static readonly Dictionary<string, Image> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The image of a layer; plain grey (and a warning) when it cannot be read.</summary>
    public static Image Get(string texture)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(texture, out var kept)) return kept;
            Image image;
            try
            {
                if (texture.StartsWith(Builtin, StringComparison.OrdinalIgnoreCase))
                    image = Make(BuiltinSize, BuiltinSize, Generate(texture[Builtin.Length..].ToLowerInvariant()));
                else
                {
                    var (rgba, width, height) = Texture.Decode(ModelCache.ResolvePath(texture));
                    image = Make(width, height, rgba);
                }
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Warn($"Terrain texture '{texture}' could not be loaded: {e.Message}");
                image = Make(1, 1, new byte[] { 128, 128, 128, 255 });
            }
            return Cache[texture] = image;
        }
    }

    /// <summary>Reads the file again the next time (it was replaced).</summary>
    public static void Forget(string texture)
    {
        lock (Cache) Cache.Remove(texture);
    }

    private static Image Make(int width, int height, byte[] rgba)
    {
        // Averaged in linear light, which is what vertex colours are
        var linear = new float[256];
        for (int i = 0; i < 256; i++) linear[i] = MathF.Pow(i / 255f, 2.2f);
        double r = 0, g = 0, b = 0;
        int count = width * height;
        for (int i = 0; i < count; i++)
        {
            r += linear[rgba[i * 4]];
            g += linear[rgba[i * 4 + 1]];
            b += linear[rgba[i * 4 + 2]];
        }
        return new Image(rgba, width, height, new Vector3((float)(r / count), (float)(g / count), (float)(b / count)));
    }

    /// <summary>The image scaled to a square of <paramref name="size"/> pixels (bilinear, wrapping).</summary>
    public static byte[] Resized(Image image, int size)
    {
        if (image.Width == size && image.Height == size) return image.Rgba;
        var source = image.Rgba;
        int w = image.Width, h = image.Height;
        // Halved first while much too big, so that shrinking does not skip pixels
        while (w >= size * 2 && h >= size * 2)
        {
            int hw = w / 2, hh = h / 2;
            var half = new byte[hw * hh * 4];
            for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
            for (int c = 0; c < 4; c++)
            {
                int a = (y * 2 * w + x * 2) * 4 + c;
                half[(y * hw + x) * 4 + c] = (byte)((source[a] + source[a + 4] + source[a + w * 4] + source[a + w * 4 + 4] + 2) / 4);
            }
            source = half;
            w = hw;
            h = hh;
        }

        var result = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            float sy = (y + 0.5f) * h / size - 0.5f;
            int y0 = (int)MathF.Floor(sy);
            float ty = sy - y0;
            int top = (y0 + h) % h, bottom = (y0 + 1) % h;
            for (int x = 0; x < size; x++)
            {
                float sx = (x + 0.5f) * w / size - 0.5f;
                int x0 = (int)MathF.Floor(sx);
                float tx = sx - x0;
                int left = (x0 + w) % w, right = (x0 + 1) % w;
                for (int c = 0; c < 4; c++)
                {
                    float a = source[(top * w + left) * 4 + c] * (1 - tx) + source[(top * w + right) * 4 + c] * tx;
                    float b = source[(bottom * w + left) * 4 + c] * (1 - tx) + source[(bottom * w + right) * 4 + c] * tx;
                    result[(y * size + x) * 4 + c] = (byte)(a * (1 - ty) + b * ty + 0.5f);
                }
            }
        }
        return result;
    }

    // ---- the engine's textures -------------------------------------------------------------------

    private static byte[] Generate(string name)
    {
        var pixels = new byte[BuiltinSize * BuiltinSize * 4];
        for (int y = 0; y < BuiltinSize; y++)
        for (int x = 0; x < BuiltinSize; x++)
        {
            float u = (float)x / BuiltinSize, v = (float)y / BuiltinSize;
            Vector3 c = name switch
            {
                "grass" => Grass(u, v),
                "dirt" => Dirt(u, v),
                "rock" => Rock(u, v),
                "sand" => Sand(u, v),
                "snow" => Snow(u, v),
                _ => throw new ArgumentException($"There is no built-in terrain texture '{name}'."),
            };
            int i = (y * BuiltinSize + x) * 4;
            pixels[i] = (byte)Math.Clamp(c.X, 0f, 255f);
            pixels[i + 1] = (byte)Math.Clamp(c.Y, 0f, 255f);
            pixels[i + 2] = (byte)Math.Clamp(c.Z, 0f, 255f);
            pixels[i + 3] = 255;
        }
        return pixels;
    }

    private static Vector3 Grass(float u, float v)
    {
        float patches = Fbm(u, v, 4, 3), blades = Fbm(u + Noise(u, v, 32, 1) * 0.02f, v, 128, 2), tips = Noise(u, v, 256, 3);
        var color = Vector3.Lerp(new Vector3(68, 96, 36), new Vector3(104, 130, 50), Smooth(0.25f, 0.75f, patches));
        return color * (0.55f + blades * 0.75f + tips * 0.2f);
    }

    private static Vector3 Dirt(float u, float v)
    {
        float patches = Fbm(u, v, 5, 4), grain = Fbm(u, v, 64, 5);
        var color = Vector3.Lerp(new Vector3(88, 62, 40), new Vector3(140, 106, 72), Smooth(0.25f, 0.75f, patches));
        float pebble = Smooth(0.72f, 0.82f, Noise(u, v, 40, 6));
        color = Vector3.Lerp(color, new Vector3(160, 145, 125), pebble * 0.8f);
        return color * (0.7f + grain * 0.6f);
    }

    private static Vector3 Rock(float u, float v)
    {
        float warp = Fbm(u, v, 6, 7) * 0.12f;
        float crack = 1f - MathF.Abs(Fbm(u + warp, v + warp, 8, 8) * 2f - 1f);
        float tone = Fbm(u, v, 4, 9), grain = Fbm(u, v, 96, 10);
        var color = Vector3.Lerp(new Vector3(104, 102, 100), new Vector3(156, 151, 142), Smooth(0.25f, 0.75f, tone));
        return color * (1f - Smooth(0.86f, 0.99f, crack) * 0.45f) * (0.7f + grain * 0.6f);
    }

    private static Vector3 Sand(float u, float v)
    {
        float warp = Fbm(u, v, 4, 11);
        float ripple = 0.5f + 0.5f * MathF.Sin((v * 14f + warp * 2.5f) * MathF.Tau);
        float grain = Noise(u, v, 256, 12);
        var color = Vector3.Lerp(new Vector3(194, 166, 115), new Vector3(214, 189, 138), Fbm(u, v, 6, 13));
        return color * (0.9f + ripple * 0.09f + grain * 0.14f);
    }

    private static Vector3 Snow(float u, float v)
    {
        float drift = Fbm(u, v, 5, 14), grain = Noise(u, v, 256, 15);
        var color = Vector3.Lerp(new Vector3(212, 222, 240), new Vector3(246, 248, 252), Smooth(0.25f, 0.75f, drift));
        return color * (0.96f + grain * 0.06f);
    }

    private static float Smooth(float from, float to, float x)
    {
        float t = Math.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Four octaves of <see cref="Noise"/>, 0..1.</summary>
    private static float Fbm(float u, float v, int cells, int seed)
    {
        float sum = 0f, weight = 0.5333f;
        for (int i = 0; i < 4; i++, cells *= 2, weight *= 0.5f) sum += Noise(u, v, cells, seed + i * 31) * weight;
        return sum;
    }

    /// <summary>Value noise, 0..1, that repeats every 1 in u and v (<paramref name="cells"/> bumps across).</summary>
    private static float Noise(float u, float v, int cells, int seed)
    {
        float x = u * cells, y = v * cells;
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        int x0 = ((ix % cells) + cells) % cells, y0 = ((iy % cells) + cells) % cells;
        int x1 = (x0 + 1) % cells, y1 = (y0 + 1) % cells;
        float a = Hash(x0, y0, seed), b = Hash(x1, y0, seed), c = Hash(x0, y1, seed), d = Hash(x1, y1, seed);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)seed * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFu) / 65535f;
        }
    }
}
