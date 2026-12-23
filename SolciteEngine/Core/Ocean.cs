using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// FFT ocean waves (Tessendorf, "Simulating Ocean Water"): a square patch of sea whose surface is the sum of thousands of
/// waves drawn at random from an ocean spectrum (Phillips, with the energy spread around the wind direction), each moving
/// at the speed real water waves of its length move. Every frame the spectrum is advanced in time and turned into a
/// height field, slopes and sideways (choppy) displacement with inverse FFTs: on the GPU (<see cref="GpuOceanWaves"/>) or, on
/// OpenGL 4.1, on the CPU (<see cref="OceanWaves"/>). Both draw the same waves; the GPU's have finer ones on top.
/// The patch tiles seamlessly; <see cref="Water"/> samples it twice at different scales and angles so the repetition
/// does not show. Foam is where the choppy displacement folds the surface (the Jacobian drops below 1).
/// </summary>
internal abstract class Ocean : IDisposable
{
    /// <summary>The waves both versions share: the lowest 128 x 128 frequencies.</summary>
    protected const int SharedSize = 128;
    private const float Gravity = 9.81f;

    // Initial spectrum h0(k), conj(h0(-k)), angular frequency and wave vector per frequency.
    protected readonly float[] H0Re, H0Im, H0cRe, H0cIm, Omega, Kx, Kz;

    private (float patch, float windLength, Vector2 wind, float spread) _spectrumKey = (-1f, 0f, Vector2.Zero, 0f);

    protected Ocean(int size)
    {
        Size = size;
        int cells = size * size;
        (H0Re, H0Im, H0cRe, H0cIm) = (new float[cells], new float[cells], new float[cells], new float[cells]);
        (Omega, Kx, Kz) = (new float[cells], new float[cells], new float[cells]);
        DisplacementTexture = CreateTexture(PixelInternalFormat.Rgba16f);
        SlopeTexture = CreateTexture(PixelInternalFormat.Rg16f);
    }

    /// <summary>The GPU version where OpenGL 4.3 is available, else the CPU one.</summary>
    public static Ocean Create()
    {
        if (GraphicsApi.HasGL43)
        {
            try { return new GpuOceanWaves(); }
            catch (Exception e) when (e is InvalidOperationException or IOException)
            {
                Log.Warn($"Ocean waves run on the CPU: {e.Message}");
            }
        }
        return new OceanWaves();
    }

    /// <summary>Cells along each side of the patch.</summary>
    public int Size { get; }

    /// <summary>GL texture (RGBA16F, repeat, mipmapped): height, displacement x, displacement z, foam 0..1.</summary>
    public int DisplacementTexture { get; }

    /// <summary>GL texture (RG16F, repeat, mipmapped): slope of the height field along x and z.</summary>
    public int SlopeTexture { get; }

    /// <summary>Metres covered by the patch (the textures repeat every PatchSize metres).</summary>
    public float PatchSize { get; private set; } = 40f;

    /// <summary>
    /// Brings the waves towards time <paramref name="time"/> (rebuilding the spectrum if the settings changed). Must run on
    /// the GL thread. Changes the program in use.
    /// </summary>
    public void Update(float time, float waveLength, float waveHeight, float choppiness, Vector2 windDirection, float spread)
    {
        // The dominant wavelength of the Phillips spectrum is about 8.9 x its wind length L = V^2 / g.
        float patch = MathF.Max(waveLength * 8f, 8f);
        var wind = windDirection.LengthSquared > 1e-6f ? windDirection.Normalized() : Vector2.UnitX;
        var key = (patch, MathF.Max(waveLength, 0.05f) / 8.9f, wind, Math.Clamp(spread, 0f, 90f));
        bool rebuilt = key != _spectrumKey;
        if (rebuilt)
        {
            BeforeRebuild();
            _spectrumKey = key;
            PatchSize = patch;
            BuildSpectrum(patch, key.Item2, wind, key.Item4);
            SpectrumChanged();
        }
        Advance(time, waveHeight, Math.Clamp(choppiness, 0f, 1f) * 1.3f, rebuilt);
    }

    /// <summary>The spectrum arrays are about to be rewritten.</summary>
    protected virtual void BeforeRebuild() { }

    /// <summary>The spectrum arrays hold new waves.</summary>
    protected abstract void SpectrumChanged();

    protected abstract void Advance(float time, float waveHeight, float chop, bool rebuilt);

    /// <summary>The last known heights in metres, row by row.</summary>
    protected abstract float[] Heights { get; }

    /// <summary>Height in metres (WaveHeight already applied) of the last update at world (x, z), bilinear, tiling.</summary>
    public float GetHeight(float x, float z)
    {
        var heights = Heights;
        int n = Size;
        float texel = PatchSize / n;
        float fx = x / texel, fz = z / texel;
        int x0 = (int)MathF.Floor(fx), z0 = (int)MathF.Floor(fz);
        float tx = fx - x0, tz = fz - z0;
        float H(int ix, int iz) => heights[(((iz % n) + n) % n) * n + (((ix % n) + n) % n)];
        return (H(x0, z0) * (1 - tx) + H(x0 + 1, z0) * tx) * (1 - tz) + (H(x0, z0 + 1) * (1 - tx) + H(x0 + 1, z0 + 1) * tx) * tz;
    }

    /// <summary>
    /// Fills the spectrum arrays (frequency zero in the middle). The random numbers go to the shared waves first, so both
    /// versions get the same sea.
    /// </summary>
    private void BuildSpectrum(float patch, float windLength, Vector2 wind, float spread)
    {
        int size = Size;
        // How tightly the waves follow the wind: spread 0 = cos^12, 90 = almost no preference.
        float exponent = 1f + 11f * (1f - spread / 90f);
        // Waves shorter than about two texels cannot be represented (they alias into noise): damp them away.
        float damping = patch / size * 0.7f;
        var random = new Random(20240607);
        int first = (size - SharedSize) / 2, last = first + SharedSize;
        for (int m = first; m < last; m++)
        for (int n = first; n < last; n++) Wave(m, n);
        for (int m = 0; m < size; m++)
        for (int n = 0; n < size; n++)
            if (m < first || m >= last || n < first || n >= last) Wave(m, n);

        for (int m = 0; m < size; m++)
        for (int n = 0; n < size; n++)
        {
            int i = m * size + n, j = ((size - m) % size) * size + (size - n) % size;   // the index of -k
            H0cRe[i] = H0Re[j];
            H0cIm[i] = -H0Im[j];
        }

        void Wave(int m, int n)
        {
            int i = m * size + n;
            float kx = MathF.Tau * (n - size / 2) / patch, kz = MathF.Tau * (m - size / 2) / patch;
            float k = MathF.Sqrt(kx * kx + kz * kz);
            Kx[i] = kx;
            Kz[i] = kz;
            Omega[i] = MathF.Sqrt(Gravity * k);

            float p = 0f;
            if (k > 1e-6f)
            {
                float cos = (kx * wind.X + kz * wind.Y) / k;
                float directional = MathF.Pow(MathF.Abs(cos), exponent) * (cos < 0f ? 0.25f : 1f);   // little against the wind
                float kl = k * windLength;
                p = MathF.Exp(-1f / (kl * kl)) / (k * k * k * k) * directional * MathF.Exp(-k * k * damping * damping);
            }
            float amplitude = MathF.Sqrt(p * 0.5f);
            H0Re[i] = Gaussian(random) * amplitude;
            H0Im[i] = Gaussian(random) * amplitude;
        }
    }

    private static float Gaussian(Random random)
    {
        double u1 = 1.0 - random.NextDouble(), u2 = random.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    // ---- GL ----------------------------------------------------------------------------------------

    /// <summary>
    /// The texture unit used for creating and uploading (never one the shaders sample from): binding on whatever unit
    /// happens to be active would silently replace a texture the next draw expects there.
    /// </summary>
    protected const TextureUnit WorkUnit = TextureUnit.Texture15;

    private int CreateTexture(PixelInternalFormat format)
    {
        int handle = GL.GenTexture();
        GL.ActiveTexture(WorkUnit);
        GL.BindTexture(TextureTarget.Texture2D, handle);
        var pixelFormat = format == PixelInternalFormat.Rg16f ? PixelFormat.Rg : PixelFormat.Rgba;
        GL.TexImage2D(TextureTarget.Texture2D, 0, format, Size, Size, 0, pixelFormat, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.GetFloat((GetPName)0x84FF, out float maxAnisotropy);   // GL_MAX_TEXTURE_MAX_ANISOTROPY (0 if unsupported)
        if (maxAnisotropy > 1f) GL.TexParameter(TextureTarget.Texture2D, (TextureParameterName)0x84FE, MathF.Min(8f, maxAnisotropy));
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        return handle;
    }

    protected void GenerateMipmaps()
    {
        GL.ActiveTexture(WorkUnit);
        GL.BindTexture(TextureTarget.Texture2D, DisplacementTexture);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        GL.BindTexture(TextureTarget.Texture2D, SlopeTexture);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
    }

    public virtual void Dispose()
    {
        GL.DeleteTexture(DisplacementTexture);
        GL.DeleteTexture(SlopeTexture);
    }
}
