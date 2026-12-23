using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The <see cref="Ocean"/> in compute shaders (ocean.comp, OpenGL 4.3): 256 x 256 waves, four times the CPU version's, in
/// the frame that shows them. The CPU only starts it. The heights come back through fences, two or three frames
/// late and without waiting, for objects that float (<see cref="Water.GetHeightAt"/>).
/// </summary>
internal sealed class GpuOceanWaves : Ocean
{
    private const int N = 256;   // the same in ocean.comp
    private const int Slots = 3;

    private readonly Shader _compute;
    private readonly int _spectrum, _fields;
    private readonly int[] _heightBuffers = new int[Slots];
    private readonly IntPtr[] _fences = new IntPtr[Slots];
    private readonly float[] _heights = new float[N * N];
    private readonly Vector4[] _upload = new Vector4[2 * N * N + N / 2];
    private int _slot;
    private float _unitScale = 1f;
    private bool _hasHeights, _disposed;
    private (float time, float height, float chop) _last = (float.NaN, 0f, 0f);

    public GpuOceanWaves() : base(N)
    {
        try
        {
            _compute = Shader.Compute(Path.Combine(AppContext.BaseDirectory, "Shaders", "ocean.comp"));
        }
        catch
        {
            base.Dispose();
            throw;
        }
        for (int k = 0; k < N / 2; k++)
            _upload[2 * N * N + k] = new Vector4(MathF.Cos(MathF.Tau * k / N), MathF.Sin(MathF.Tau * k / N), 0f, 0f);

        _spectrum = CreateBuffer(_upload.Length * Vector4.SizeInBytes, BufferUsageHint.StaticDraw);
        _fields = CreateBuffer(2 * N * N * Vector4.SizeInBytes, BufferUsageHint.DynamicCopy);
        for (int i = 0; i < Slots; i++) _heightBuffers[i] = CreateBuffer(N * N * sizeof(float), BufferUsageHint.StreamRead);
    }

    protected override float[] Heights => _heights;

    private static int CreateBuffer(int bytes, BufferUsageHint usage)
    {
        int buffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, bytes, IntPtr.Zero, usage);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        return buffer;
    }

    protected override void BeforeRebuild()
    {
        for (int i = 0; i < Slots; i++)   // heights of the old sea still on their way
        {
            if (_fences[i] != IntPtr.Zero) GL.DeleteSync(_fences[i]);
            _fences[i] = IntPtr.Zero;
        }
    }

    protected override void SpectrumChanged()
    {
        double sum = 0;
        for (int m = 0; m < N; m++)
        for (int n = 0; n < N; n++)
        {
            int i = m * N + n;
            // The highest frequency has no opposite, so its slopes would not come out real: left out (it is damped to nothing)
            bool edge = m == 0 || n == 0;
            _upload[2 * i] = edge ? Vector4.Zero : new Vector4(H0Re[i], H0Im[i], H0cRe[i], H0cIm[i]);
            _upload[2 * i + 1] = new Vector4(Kx[i], Kz[i], Omega[i], 0f);
            // Parseval: the mean square height of the surface at t = 0 is the sum of its waves' squares
            double re = _upload[2 * i].X + _upload[2 * i].Z, im = _upload[2 * i].Y + _upload[2 * i].W;
            sum += re * re + im * im;
        }
        _unitScale = sum > 1e-24 ? (float)(0.5 / Math.Sqrt(sum)) : 0f;   // an RMS of 0.5 per metre of WaveHeight

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _spectrum);
        GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, _upload.Length * Vector4.SizeInBytes, _upload);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    protected override void Advance(float time, float waveHeight, float chop, bool rebuilt)
    {
        for (int i = 0; i < Slots; i++) Collect((_slot + i) % Slots, wait: false);   // oldest first
        var state = (time, waveHeight, chop);
        if (state == _last && !rebuilt) return;
        _last = state;

        Collect(_slot, wait: true);   // only waits when the GPU is three frames behind
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, _spectrum);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _fields);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, _heightBuffers[_slot]);
        GL.BindImageTexture(0, DisplacementTexture, 0, false, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba16f);
        GL.BindImageTexture(1, SlopeTexture, 0, false, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rg16f);
        _compute.Use();
        _compute.SetFloat("uTime", time);
        _compute.SetFloat("uScale", waveHeight * _unitScale);
        _compute.SetFloat("uChop", chop);
        _compute.SetFloat("uTexel", PatchSize / N);
        for (int pass = 0; pass < 4; pass++)
        {
            _compute.SetInt("uPass", pass);
            GL.DispatchCompute(N, 1, 1);
            GL.MemoryBarrier(pass < 3
                ? MemoryBarrierFlags.ShaderStorageBarrierBit
                : MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.TextureUpdateBarrierBit |
                  MemoryBarrierFlags.FramebufferBarrierBit | MemoryBarrierFlags.BufferUpdateBarrierBit);
        }
        for (int i = 0; i < 3; i++) GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, i, 0);
        GenerateMipmaps();

        _fences[_slot] = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
        if (rebuilt || !_hasHeights) Collect(_slot, wait: true);   // objects must not float on last sea's waves, or on none
        _slot = (_slot + 1) % Slots;
    }

    /// <summary>Takes in the heights of one slot if the GPU has finished them (or waits until it has).</summary>
    private void Collect(int slot, bool wait)
    {
        if (_fences[slot] == IntPtr.Zero) return;
        var status = GL.ClientWaitSync(_fences[slot], ClientWaitSyncFlags.SyncFlushCommandsBit, wait ? 1_000_000_000L : 0L);
        if (status == WaitSyncStatus.TimeoutExpired && !wait) return;
        GL.DeleteSync(_fences[slot]);
        _fences[slot] = IntPtr.Zero;

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _heightBuffers[slot]);
        var mapped = GL.MapBufferRange(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, N * N * sizeof(float), BufferAccessMask.MapReadBit);
        if (mapped != IntPtr.Zero)
        {
            Marshal.Copy(mapped, _heights, 0, _heights.Length);
            GL.UnmapBuffer(BufferTarget.ShaderStorageBuffer);
            _hasHeights = true;
        }
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        base.Dispose();
        _compute.Dispose();
        GL.DeleteBuffer(_spectrum);
        GL.DeleteBuffer(_fields);
        foreach (int buffer in _heightBuffers) GL.DeleteBuffer(buffer);
        foreach (var fence in _fences) if (fence != IntPtr.Zero) GL.DeleteSync(fence);
    }
}
