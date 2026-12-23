// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Redoes SAAIL's probes with rays instead of pictures: a compute shader (saail_trace.comp, OpenGL 4.3) follows them through
/// the <see cref="GlobalField"/> and takes the light where they end from the <see cref="LightingCache"/>, or from the sky.
/// It also finds where a probe can stand, from the same field. The results go where the pictures' would
/// (<see cref="IrradianceMaps"/>), so whatever takes the light does not see the difference.
/// </summary>
internal sealed class ProbeTracer : IDisposable
{
    /// <summary>Rays in a group, which is what a probe sends out in a turn. The same in saail_trace.comp.</summary>
    public const int GroupRays = 64;

    [StructLayout(LayoutKind.Sequential)]
    private struct Job
    {
        public Vector4i At;
        public Vector4 Point;
    }

    private readonly Shader _trace, _state;
    private readonly int _jobs = GL.GenBuffer(), _rays = GL.GenBuffer();
    private int _rayCount;
    private Job[] _sent = Array.Empty<Job>();

    public ProbeTracer(string shaderDirectory)
    {
        _trace = Shader.Compute(Path.Combine(shaderDirectory, "saail_trace.comp"));
        _state = Shader.Compute(Path.Combine(shaderDirectory, "saail_state.comp"));
    }

    /// <summary>Groups of rays a probe has in all.</summary>
    public static int GroupsFor(SaailQuality quality) => quality switch
    {
        SaailQuality.Low => 2,
        SaailQuality.High => 8,
        _ => 4,
    };

    /// <summary>Tells the GPU which probes entered a grid, and how far the new ones have come in.</summary>
    public void SendStates(SaailGrids grids, IrradianceMaps maps)
    {
        var changed = grids.ChangedStates;
        if (changed.Count == 0) return;
        for (int i = 0; i < changed.Count; i++)
            Set(i, new Job { At = new Vector4i(grids.Texel(changed[i]), 0), Point = new Vector4(0f, 0f, 0f, grids.Shifts[changed[i]].W) });
        _state.Use();
        _state.SetInt("uShiftLayer", IrradianceMaps.ShiftLayer * maps.Counts.Z);
        Run(changed.Count, maps);
        changed.Clear();
    }

    /// <summary>Redoes <paramref name="probes"/>: one group of their rays, or all of them.</summary>
    /// <param name="atOnce">New probes are there at once instead of fading in.</param>
    public void Trace(List<int> probes, SaailGrids grids, IrradianceMaps maps, GlobalField field, LightingCache cache, int skyCube,
        int groups, bool everyRay, bool atOnce)
    {
        if (probes.Count == 0) return;
        int count = grids.Total * groups * GroupRays;
        if (_rayCount != count)
        {
            _rayCount = count;
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _rays);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, count * 2 * sizeof(uint), IntPtr.Zero, BufferUsageHint.DynamicCopy);
        }

        for (int i = 0; i < probes.Count; i++)
        {
            int index = probes[i];
            var point = grids.PointOf(index);
            bool isNew = !grids.StateOf(index).Done;
            int turn = grids.TurnOf(index);
            grids.Finish(index, around: 0, shift: Vector3.Zero, atOnce);
            Set(i, new Job { At = new Vector4i(grids.Texel(index), turn % groups), Point = new Vector4(point, isNew ? grids.Shifts[index].W : 0f) });
        }

        _trace.Use();
        _trace.SetVector3i("uCounts", grids.Counts);
        _trace.SetInt("uGroups", groups);
        _trace.SetBool("uEveryRay", everyRay);
        field.SetUniforms(_trace, grids, 0);
        cache.SetUniforms(_trace, 3);
        _trace.SetInt("uSky", 4);
        GL.Enable(EnableCap.TextureCubeMapSeamless);
        GL.ActiveTexture(TextureUnit.Texture4);
        GL.BindTexture(TextureTarget.TextureCubeMap, skyCube);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, _rays);
        Run(probes.Count, maps);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, 0);
    }

    private void Set(int i, Job job)
    {
        if (i >= _sent.Length) Array.Resize(ref _sent, Math.Max(i + 1, _sent.Length * 2));
        _sent[i] = job;
    }

    /// <summary>One work group per job.</summary>
    private void Run(int jobs, IrradianceMaps maps)
    {
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _jobs);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, jobs * Marshal.SizeOf<Job>(), _sent, BufferUsageHint.StreamDraw);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _jobs);
        GL.BindImageTexture(0, maps.Texture, 0, true, 0, TextureAccess.ReadWrite, SizedInternalFormat.Rgba16f);
        GL.DispatchCompute(jobs, 1, 1);
        GL.MemoryBarrier(MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.ShaderStorageBarrierBit);
        GL.BindImageTexture(0, 0, 0, true, 0, TextureAccess.ReadWrite, SizedInternalFormat.Rgba16f);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, 0);
    }

    public void Dispose()
    {
        _trace.Dispose();
        _state.Dispose();
        GL.DeleteBuffer(_jobs);
        GL.DeleteBuffer(_rays);
    }
}
