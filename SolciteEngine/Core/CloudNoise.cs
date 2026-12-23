namespace SolciteEngine.Core;

/// <summary>Tileable procedural noise (Perlin-Worley and Worley) used to shape and erode clouds, and their weather map.</summary>
internal static class CloudNoise
{
    /// <summary>
    /// RGBA8: R = Perlin-Worley (the base cloud shape: billowy Perlin fBm carved by a Worley fBm, stretched to 0..1),
    /// G/B/A = Worley noise at 4, 8 and 16 cells (combined in the shader into a Worley fBm that carves the shape).
    /// </summary>
    public static byte[] Shape(int size, int seed)
    {
        int count = size * size * size;
        var perlinWorley = new float[count];
        var data = new byte[count * 4];
        Parallel.For(0, size, z =>
        {
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size, v = (y + 0.5f) / size, w = (z + 0.5f) / size;
                float worley4 = Worley(u, v, w, 4, seed);
                float worley8 = Worley(u, v, w, 8, seed + 2);
                float worley16 = Worley(u, v, w, 16, seed + 3);
                float worleyFbm = worley4 * 0.625f + worley8 * 0.25f + worley16 * 0.125f;
                // Five octaves of Perlin give the shapes varied sizes; the Worley fBm rounds them into billows.
                float perlin = PerlinFbm(u, v, w, 4, 5, seed + 1);
                int i = (z * size + y) * size + x;
                perlinWorley[i] = Remap(perlin, worleyFbm - 1f, 1f, 0f, 1f);

                data[i * 4 + 1] = ToByte(worley4);
                data[i * 4 + 2] = ToByte(worley8);
                data[i * 4 + 3] = ToByte(worley16);
            }
        });
        Normalize(perlinWorley, data, 0);
        return data;
    }

    /// <summary>RGBA8: R/G/B = Worley noise at 4, 8 and 16 cells (fine detail that erodes the cloud edges).</summary>
    public static byte[] Detail(int size, int seed)
    {
        var data = new byte[size * size * size * 4];
        Parallel.For(0, size, z =>
        {
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size, v = (y + 0.5f) / size, w = (z + 0.5f) / size;
                int i = ((z * size + y) * size + x) * 4;
                data[i] = ToByte(Worley(u, v, w, 4, seed));
                data[i + 1] = ToByte(Worley(u, v, w, 8, seed + 1));
                data[i + 2] = ToByte(Worley(u, v, w, 16, seed + 2));
                data[i + 3] = 255;
            }
        });
        return data;
    }

    /// <summary>
    /// The weather map, RGBA8 and tileable: R = how much cloud (large patches of cover and clear sky), G = the cloud
    /// type (0 = flat stratus, 0.5 = stratocumulus, 1 = towering cumulus), B = a finer coverage octave. Each channel
    /// is stretched to the full 0..1 range.
    /// </summary>
    public static byte[] Weather(int size, int seed)
    {
        int count = size * size;
        var coverage = new float[count];
        var type = new float[count];
        var fine = new float[count];
        Parallel.For(0, size, y =>
        {
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                const float w = 0.37f;   // a slice through the periodic 3D noise is periodic in u and v
                int i = y * size + x;
                float perlin = PerlinFbm(u, v, w, 3, 5, seed);
                float cells = Worley(u, v, w, 6, seed + 1) * 0.65f + Worley(u, v, w, 12, seed + 2) * 0.35f;
                coverage[i] = Remap(perlin, cells - 1f, 1f, 0f, 1f);
                type[i] = PerlinFbm(u, v, w, 2, 3, seed + 3);
                fine[i] = PerlinFbm(u, v, w, 8, 3, seed + 4) * 0.6f + Worley(u, v, w, 16, seed + 5) * 0.4f;
            }
        });

        var data = new byte[count * 4];
        Normalize(coverage, data, 0);
        Normalize(type, data, 1);
        Normalize(fine, data, 2);
        for (int i = 0; i < count; i++) data[i * 4 + 3] = 255;
        return data;
    }

    /// <summary>Stretches <paramref name="values"/> to 0..1 and writes them into one channel of an RGBA8 array.</summary>
    private static void Normalize(float[] values, byte[] rgba, int channel)
    {
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in values)
        {
            min = MathF.Min(min, v);
            max = MathF.Max(max, v);
        }
        float scale = max > min ? 1f / (max - min) : 0f;
        for (int i = 0; i < values.Length; i++) rgba[i * 4 + channel] = ToByte((values[i] - min) * scale);
    }

    private static float Remap(float v, float a, float b, float c, float d) => c + (v - a) / MathF.Max(b - a, 1e-4f) * (d - c);

    private static byte ToByte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);

    /// <summary>Periodic cellular noise: 1 at a feature point, falling to 0 one cell away.</summary>
    private static float Worley(float u, float v, float w, int cells, int seed)
    {
        float px = u * cells, py = v * cells, pz = w * cells;
        int ix = (int)MathF.Floor(px), iy = (int)MathF.Floor(py), iz = (int)MathF.Floor(pz);

        float best = float.MaxValue;
        for (int dz = -1; dz <= 1; dz++)
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int cx = ix + dx, cy = iy + dy, cz = iz + dz;
            uint h = Hash(Mod(cx, cells), Mod(cy, cells), Mod(cz, cells), seed);
            float fx = cx + Rand(h, 0) - px;
            float fy = cy + Rand(h, 1) - py;
            float fz = cz + Rand(h, 2) - pz;
            best = MathF.Min(best, fx * fx + fy * fy + fz * fz);
        }
        return 1f - MathF.Min(MathF.Sqrt(best), 1f);
    }

    /// <summary>Periodic gradient-noise fBm remapped to 0..1.</summary>
    private static float PerlinFbm(float u, float v, float w, int baseCells, int octaves, int seed)
    {
        float sum = 0f, amplitude = 0.5f, total = 0f;
        int cells = baseCells;
        for (int i = 0; i < octaves; i++)
        {
            sum += Perlin(u, v, w, cells, seed + i * 31) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            cells *= 2;
        }
        return Math.Clamp(sum / total * 0.5f + 0.5f, 0f, 1f);
    }

    /// <summary>Periodic 3D gradient noise, roughly -1..1.</summary>
    private static float Perlin(float u, float v, float w, int cells, int seed)
    {
        float px = u * cells, py = v * cells, pz = w * cells;
        int ix = (int)MathF.Floor(px), iy = (int)MathF.Floor(py), iz = (int)MathF.Floor(pz);
        float fx = px - ix, fy = py - iy, fz = pz - iz;
        float sx = Fade(fx), sy = Fade(fy), sz = Fade(fz);

        float Corner(int i, int j, int k) =>
            Gradient(ix + i, iy + j, iz + k, fx - i, fy - j, fz - k, cells, seed);

        float x00 = Lerp(Corner(0, 0, 0), Corner(1, 0, 0), sx);
        float x10 = Lerp(Corner(0, 1, 0), Corner(1, 1, 0), sx);
        float x01 = Lerp(Corner(0, 0, 1), Corner(1, 0, 1), sx);
        float x11 = Lerp(Corner(0, 1, 1), Corner(1, 1, 1), sx);
        return Lerp(Lerp(x00, x10, sy), Lerp(x01, x11, sy), sz) * 1.15f;
    }

    private static float Gradient(int cx, int cy, int cz, float dx, float dy, float dz, int cells, int seed)
    {
        uint h = Hash(Mod(cx, cells), Mod(cy, cells), Mod(cz, cells), seed);
        float gx = Rand(h, 0) * 2f - 1f, gy = Rand(h, 1) * 2f - 1f, gz = Rand(h, 2) * 2f - 1f;
        return gx * dx + gy * dy + gz * dz;
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static int Mod(int x, int m) => ((x % m) + m) % m;

    private static float Rand(uint hash, int channel) => ((hash >> (channel * 10)) & 1023u) / 1023f;

    private static uint Hash(int x, int y, int z, int seed)
    {
        unchecked
        {
            uint h = (uint)seed * 747796405u + 2891336453u;
            h ^= (uint)x * 374761393u;
            h = ((h << 13) | (h >> 19)) * 1274126177u;
            h ^= (uint)y * 668265263u;
            h = ((h << 13) | (h >> 19)) * 1274126177u;
            h ^= (uint)z * 2246822519u;
            h = (h ^ (h >> 15)) * 2654435761u;
            return h ^ (h >> 16);
        }
    }
}
