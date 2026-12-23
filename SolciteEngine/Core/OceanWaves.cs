using OpenTK.Graphics.OpenGL4;

namespace SolciteEngine.Core;

/// <summary>
/// The <see cref="Ocean"/> on the CPU, for OpenGL 4.1: 128 x 128 = 16384 waves, transformed on all cores. The FFTs run on a
/// background task: each update uploads the result the previous task finished (one frame behind, which does not show) and
/// starts the next one, so the GL thread only pays for the upload.
/// </summary>
internal sealed class OceanWaves : Ocean
{
    private const int N = SharedSize;
    private const int Log2N = 7;

    // Five complex fields transformed every frame: height, slope x, slope z, displacement x, displacement z.
    private readonly float[][] _re = Enumerable.Range(0, 5).Select(_ => new float[N * N]).ToArray();
    private readonly float[][] _im = Enumerable.Range(0, 5).Select(_ => new float[N * N]).ToArray();

    // Results, double-buffered: a background task fills the back set while the front set is uploaded and read.
    private float[] _height = new float[N * N], _heightBack = new float[N * N];                    // for GetHeight (CPU)
    private float[] _displacement = new float[N * N * 4], _displacementBack = new float[N * N * 4]; // height, dx, dz, foam
    private float[] _slope = new float[N * N * 2], _slopeBack = new float[N * N * 2];               // dh/dx, dh/dz
    private Task? _work;

    private static readonly int[] BitReverse = Enumerable.Range(0, N).Select(i => Reverse(i)).ToArray();
    private static readonly float[] TwiddleRe = new float[N / 2], TwiddleIm = new float[N / 2];

    private float _unitScale = 1f;     // brings the height field to an RMS of 0.5 per metre of WaveHeight
    private float _lastTime = float.NaN;
    private bool _disposed;

    static OceanWaves()
    {
        for (int i = 0; i < N / 2; i++)
        {
            float a = MathF.Tau * i / N;   // inverse transform: e^{+i...}
            TwiddleRe[i] = MathF.Cos(a);
            TwiddleIm[i] = MathF.Sin(a);
        }
    }

    public OceanWaves() : base(N) { }

    protected override float[] Heights => _height;

    protected override void BeforeRebuild()
    {
        _work?.Wait();   // the task reads the spectrum: let it finish first
        _work = null;
    }

    protected override void SpectrumChanged()
    {
        // Normalise: one evaluation at t = 0 gives the RMS height of this spectrum.
        Evaluate(0f);
        InverseFft2D(_re[0], _im[0]);
        double sum = 0;
        for (int i = 0; i < N * N; i++) sum += _re[0][i] * (double)_re[0][i];
        float rms = (float)Math.Sqrt(sum / (N * N));
        _unitScale = rms > 1e-12f ? 0.5f / rms : 0f;
    }

    protected override void Advance(float time, float waveHeight, float chop, bool rebuilt)
    {
        if (time == _lastTime && !rebuilt) return;

        // The first time (and after a rebuild) there is nothing to show yet: compute this frame right away.
        if (_work == null && (rebuilt || !_hasResult)) StartWork(time, waveHeight, chop).Wait();
        if (_work is { IsCompleted: true })
        {
            _work.Wait();   // surfaces an exception from the task, if any
            (_height, _heightBack) = (_heightBack, _height);
            (_displacement, _displacementBack) = (_displacementBack, _displacement);
            (_slope, _slopeBack) = (_slopeBack, _slope);
            _hasResult = true;
            Upload();
            _work = null;
        }
        if (_work == null)
        {
            _lastTime = time;
            StartWork(time, waveHeight, chop);
        }
    }

    private bool _hasResult;

    private Task StartWork(float time, float waveHeight, float chop)
    {
        float scale = waveHeight * _unitScale;
        _work = Task.Run(() =>
        {
            Evaluate(time);
            Parallel.For(0, 5, f => InverseFft2D(_re[f], _im[f]));
            WriteTextures(scale, chop);
        });
        return _work;
    }

    /// <summary>h(k, t) = h0(k) e^{iwt} + conj(h0(-k)) e^{-iwt}, and the slope and displacement fields derived from it.</summary>
    private void Evaluate(float time)
    {
        Parallel.For(0, N, m =>
        {
            for (int n = 0; n < N; n++)
            {
                int i = m * N + n;
                float c = MathF.Cos(Omega[i] * time), s = MathF.Sin(Omega[i] * time);
                float hr = H0Re[i] * c - H0Im[i] * s + H0cRe[i] * c + H0cIm[i] * s;
                float hi = H0Re[i] * s + H0Im[i] * c - H0cRe[i] * s + H0cIm[i] * c;
                float kx = Kx[i], kz = Kz[i];
                float k = MathF.Sqrt(kx * kx + kz * kz);
                float ux = k > 1e-6f ? kx / k : 0f, uz = k > 1e-6f ? kz / k : 0f;

                _re[0][i] = hr;        _im[0][i] = hi;          // height
                _re[1][i] = -kx * hi;  _im[1][i] = kx * hr;     // slope x: i kx h
                _re[2][i] = -kz * hi;  _im[2][i] = kz * hr;     // slope z
                _re[3][i] = ux * hi;   _im[3][i] = -ux * hr;    // displacement x: -i kx/k h
                _re[4][i] = uz * hi;   _im[4][i] = -uz * hr;    // displacement z
            }
        });
    }

    private void WriteTextures(float scale, float chop)
    {
        Parallel.For(0, N, z =>
        {
            for (int x = 0; x < N; x++)
            {
                int i = z * N + x;
                float sign = ((x + z) & 1) == 0 ? scale : -scale;   // undoes the centred frequency layout
                float h = _re[0][i] * sign;
                _heightBack[i] = h;
                _displacementBack[i * 4] = h;
                _displacementBack[i * 4 + 1] = _re[3][i] * sign * chop;
                _displacementBack[i * 4 + 2] = _re[4][i] * sign * chop;
                _slopeBack[i * 2] = _re[1][i] * sign;
                _slopeBack[i * 2 + 1] = _re[2][i] * sign;
            }
        });

        // Foam: the Jacobian of the choppy displacement. Below ~0.6 the surface is about to fold into a breaking crest.
        float texel = PatchSize / N;
        var d = _displacementBack;
        Parallel.For(0, N, z =>
        {
            for (int x = 0; x < N; x++)
            {
                int i = z * N + x;
                int right = z * N + (x + 1) % N, left = z * N + (x + N - 1) % N;
                int up = ((z + 1) % N) * N + x, down = ((z + N - 1) % N) * N + x;
                float dxdx = (d[right * 4 + 1] - d[left * 4 + 1]) / (2f * texel);
                float dzdz = (d[up * 4 + 2] - d[down * 4 + 2]) / (2f * texel);
                float dxdz = (d[up * 4 + 1] - d[down * 4 + 1]) / (2f * texel);
                float jacobian = (1f + dxdx) * (1f + dzdz) - dxdz * dxdz;
                d[i * 4 + 3] = Math.Clamp((0.75f - jacobian) * 2.5f, 0f, 1f);
            }
        });
    }

    // ---- FFT ---------------------------------------------------------------------------------------

    /// <summary>In-place inverse 2D FFT (rows, then columns), unnormalised.</summary>
    private static void InverseFft2D(float[] re, float[] im)
    {
        Parallel.For(0, N, row => Fft(re, im, row * N, 1));
        Parallel.For(0, N, column => Fft(re, im, column, N));
    }

    /// <summary>Radix-2 inverse FFT of N values starting at <paramref name="start"/>, every <paramref name="stride"/>.</summary>
    private static void Fft(float[] re, float[] im, int start, int stride)
    {
        Span<float> r = stackalloc float[N], m = stackalloc float[N];
        for (int i = 0; i < N; i++)
        {
            int j = start + BitReverse[i] * stride;
            r[i] = re[j];
            m[i] = im[j];
        }
        for (int size = 2, step = N / 2; size <= N; size *= 2, step /= 2)
        {
            int half = size / 2;
            for (int block = 0; block < N; block += size)
            for (int k = 0; k < half; k++)
            {
                float wr = TwiddleRe[k * step], wi = TwiddleIm[k * step];
                int a = block + k, b = a + half;
                float tr = r[b] * wr - m[b] * wi, ti = r[b] * wi + m[b] * wr;
                r[b] = r[a] - tr;
                m[b] = m[a] - ti;
                r[a] += tr;
                m[a] += ti;
            }
        }
        for (int i = 0; i < N; i++)
        {
            int j = start + i * stride;
            re[j] = r[i];
            im[j] = m[i];
        }
    }

    private static int Reverse(int value)
    {
        int result = 0;
        for (int bit = 0; bit < Log2N; bit++) result |= ((value >> bit) & 1) << (Log2N - 1 - bit);
        return result;
    }

    private void Upload()
    {
        GL.ActiveTexture(WorkUnit);
        GL.BindTexture(TextureTarget.Texture2D, DisplacementTexture);
        GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, N, N, PixelFormat.Rgba, PixelType.Float, _displacement);
        GL.BindTexture(TextureTarget.Texture2D, SlopeTexture);
        GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, N, N, PixelFormat.Rg, PixelType.Float, _slope);
        GenerateMipmaps();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        base.Dispose();
    }
}
