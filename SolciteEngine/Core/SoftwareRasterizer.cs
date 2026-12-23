// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// SAOS: draws the clusters whose triangles are only a few pixels large with compute shaders (the idea behind Unreal's
/// Nanite), as graphics cards are slow at triangles that small. <see cref="ClusterCuller"/> lists them while it picks
/// what to draw; <see cref="Rasterize"/> then finds the nearest triangle at every sample of the picture
/// (cluster_raster.comp), and <see cref="Shade"/> lights each draw's pixels with lit.frag itself, once per pixel and not
/// once per triangle, writing colour and depth as if the triangles had been drawn.
/// </summary>
/// <remarks>
/// A pass goes: <see cref="BeginPass"/>, the draws (<see cref="Add"/>), <see cref="Rasterize"/>, then the same draws again
/// in the same order, each calling <see cref="Shade"/>.
/// </remarks>
internal sealed class SoftwareRasterizer : IDisposable
{
    private const int MostRecords = 1 << 20;     // clusters a pass; the graphics card draws what is over
    private const int MostPerDraw = 65535;       // a dispatch's limit
    private const int MostSamples = 8;
    private const int EntryUnit = 81;            // next to ClusterCuller's own, above what materials and the engine use

    /// <summary>One copy of a mesh as the shaders read it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Copy
    {
        public Matrix4 Model;
        public Vector4 Normal0, Normal1, Normal2;   // w = the decals' mask, in the first two
    }

    /// <summary>One draw: where its clusters are listed. Without room, the graphics card draws them all.</summary>
    internal readonly record struct Entry(Mesh Mesh, int Header, int FirstRecord, int Room, int FirstCopy, bool Cull);

    private Shader? _raster;
    private readonly string _shaderDirectory;
    private readonly long _mostBytes = GL.GetInteger64((GetPName)All.MaxShaderStorageBlockSize);
    private readonly List<Entry> _entries = new();
    private readonly List<Copy> _copies = new();
    private int _next, _used, _wanted, _room;
    private int _records, _copyBuffer, _entryTexture, _vertexArray;
    private int _triangles, _depths, _framebuffer;
    private Vector2i _size, _grid;
    private int _samples;
    private readonly int[] _places = new int[MostSamples * 2];
    private bool _depthCleared;

    public SoftwareRasterizer(string shaderDirectory) => _shaderDirectory = shaderDirectory;

    /// <summary>The driver would not take the shaders: the graphics card draws everything.</summary>
    public bool Broken { get; private set; }

    /// <summary>Compiles the shaders when something first needs them.</summary>
    private bool Compiled()
    {
        if (Broken) return false;
        if (_raster != null && _lit != null) return true;
        try
        {
            _raster ??= Shader.Compute(Path.Combine(_shaderDirectory, "cluster_raster.comp"));
            _ = Lit;
            return true;
        }
        catch (InvalidOperationException e)
        {
            Broken = true;
            Log.Warn($"Software rasterizer off, small triangles are left to the graphics card: {e.Message}");
            return false;
        }
    }

    /// <summary>The longest edge, in pixels, a cluster's triangles may have. Over 16 the shader's whole numbers might not do.</summary>
    public float TrianglePixels { get => _trianglePixels; set => _trianglePixels = Math.Clamp(value, 0.5f, 16f); }
    private float _trianglePixels = 8f;

    private Shader? _lit;

    /// <summary>lit.frag for these triangles, compiled when first needed.</summary>
    public Shader Lit => _lit ??= new Shader(Path.Combine(_shaderDirectory, "software_surface.vert"),
        Path.Combine(_shaderDirectory, "lit.frag"), "#define SOFTWARE_RASTER\n");

    public Shader? LitIfUsed => _lit;

    /// <summary>The clusters' list, which the culling shader fills.</summary>
    public int Records => _records;

    public Vector2 Screen => _size;

    /// <summary>True when some draw of the pass had room on the list.</summary>
    public bool HasEntries => _used > 0;

    /// <summary>Gets ready to draw into <paramref name="scene"/>. False if it cannot be done.</summary>
    public bool BeginFrame(Framebuffer scene)
    {
        if (_size != new Vector2i(scene.Width, scene.Height) || _wantedSamples != scene.Samples)
        {
            FreeTargets();
            _size = new Vector2i(scene.Width, scene.Height);
            _wantedSamples = scene.Samples;
            // As many as were asked for, or more, and where they are is the driver's choice
            GL.GetInteger(GetPName.DrawFramebufferBinding, out int bound);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, scene.Handle);
            GL.GetInteger(GetPName.Samples, out int samples);
            _samples = Math.Max(samples, 1);
            _grid = _samples switch { 1 => new(1, 1), 2 => new(2, 1), <= 4 => new(2, 2), _ => new(4, 2) };
            (_places[0], _places[1]) = (128, 128);
            var place = new float[2];
            for (int i = 0; i < _samples && _samples is > 1 and <= MostSamples; i++)
            {
                GL.GetMultisample(GetMultisamplePName.SamplePosition, i, place);
                (_places[i * 2], _places[i * 2 + 1]) = ((int)MathF.Round(place[0] * 256f), (int)MathF.Round(place[1] * 256f));
            }
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, bound);
        }
        _depthCleared = false;
        return _samples <= MostSamples && Math.Max(_size.X * _grid.X, _size.Y * _grid.Y) <= GL.GetInteger(GetPName.MaxTextureSize);
    }

    private int _wantedSamples = -1;

    /// <summary>Starts a list. What the passes before it drew this frame still hides what this one draws.</summary>
    public void BeginPass()
    {
        _entries.Clear();
        _copies.Clear();
        _used = _next = 0;
        if (_records == 0) _records = GL.GenBuffer();
        // Grown between passes only: a new buffer would lose this one's list
        int wanted = Math.Clamp(_wanted, 1 << 16, MostRecords);
        if (wanted > _room)
        {
            _room = Math.Max(wanted, Math.Min(_room * 2, MostRecords));
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _records);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, _room * 4 * sizeof(uint), IntPtr.Zero, BufferUsageHint.DynamicCopy);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        }
        _wanted = 0;
    }

    /// <summary>Gives a draw its place. Every draw of the pass must take one, whether it may use it or not.</summary>
    /// <param name="header">The draw's place among the culler's entries.</param>
    /// <param name="most">How many clusters it can draw at most.</param>
    public Entry Add(Mesh mesh, bool allowed, int header, int most, bool cull)
    {
        most = Math.Min(most, MostPerDraw);
        var entry = new Entry(mesh, header, _used, 0, _copies.Count, cull);
        if (allowed && Fits(mesh) && Compiled())
        {
            _wanted = Math.Min(_wanted + most, MostRecords);
            // Less than it might need is fine: the graphics card draws the rest
            entry = entry with { Room = Math.Min(most, _room - _used) };
            _used += entry.Room;
        }
        _entries.Add(entry);
        return entry;
    }

    /// <summary>Whether the shaders can read all of the mesh.</summary>
    private bool Fits(Mesh mesh) => mesh.Streamed != null || mesh.FullBuffers.Bytes <= _mostBytes;

    public void AddCopy(in Matrix4 model) => _copies.Add(new Copy { Model = model });

    public void AddCopy(in InstanceData copy)
    {
        var n = copy.NormalMatrix;
        _copies.Add(new Copy
        {
            Model = copy.Model,
            Normal0 = new Vector4(n.Row0, BitConverter.Int32BitsToSingle(copy.DecalMask.X)),
            Normal1 = new Vector4(n.Row1, BitConverter.Int32BitsToSingle(copy.DecalMask.Y)),
            Normal2 = new Vector4(n.Row2, 0f),
        });
    }

    /// <summary>Finds the nearest listed triangle at every sample.</summary>
    /// <param name="entries">The culler's entries: how many clusters each draw was given.</param>
    public void Rasterize(Matrix4 view, Matrix4 projection, int entries)
    {
        MakeTargets();
        GL.GetInteger(GetPName.DrawFramebufferBinding, out int bound);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _framebuffer);
        GL.ClearBuffer(ClearBuffer.Color, 0, new[] { uint.MaxValue, 0u, 0u, 0u });
        if (!_depthCleared) GL.ClearBuffer(ClearBuffer.Color, 1, new[] { uint.MaxValue, 0u, 0u, 0u });
        _depthCleared = true;
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, bound);

        if (_copyBuffer == 0) _copyBuffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _copyBuffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, _copies.Count * Marshal.SizeOf<Copy>(),
            ref MemoryMarshal.GetReference(CollectionsMarshal.AsSpan(_copies)), BufferUsageHint.StreamDraw);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        if (_entryTexture == 0)
        {
            _entryTexture = GL.GenTexture();
            GL.ActiveTexture(TextureUnit.Texture0 + EntryUnit);
            GL.BindTexture(TextureTarget.TextureBuffer, _entryTexture);
            GL.TexBuffer(TextureBufferTarget.TextureBuffer, SizedInternalFormat.Rgba32ui, entries);
            GL.ActiveTexture(TextureUnit.Texture0);
        }

        _raster!.Use();
        _raster.SetMatrix4("uView", view);
        _raster.SetMatrix4("uProjection", projection);
        _raster.SetVector2("uScreen", _size);
        SetSamples(_raster);
        GL.BindImageTexture(0, _triangles, 0, false, 0, TextureAccess.ReadWrite, SizedInternalFormat.R32ui);
        GL.BindImageTexture(1, _depths, 0, false, 0, TextureAccess.ReadWrite, SizedInternalFormat.R32ui);
        GL.BindBuffer(BufferTarget.DispatchIndirectBuffer, entries);
        // Every depth before the first name: a triangle must know whether it is the nearest of all
        for (int pass = 0; pass < 2; pass++)
        {
            _raster.SetBool("uNames", pass == 1);
            foreach (var entry in _entries)
            {
                if (entry.Room == 0) continue;
                BindGeometry(_raster, entry);
                _raster.SetBool("uCull", entry.Cull);
                GL.DispatchComputeIndirect((IntPtr)(entry.Header * 4 * sizeof(uint)));
            }
            GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);
        }
        GL.BindBuffer(BufferTarget.DispatchIndirectBuffer, 0);
        Unbind();
        GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit |
                         MemoryBarrierFlags.ShaderStorageBarrierBit | MemoryBarrierFlags.FramebufferBarrierBit);
        _next = 0;
    }

    /// <summary>Tells <see cref="Lit"/> what stays the same for all draws of a frame.</summary>
    public void SetFrame(Camera camera)
    {
        var lit = Lit;
        SetSamples(lit);
        lit.SetInt("uEntries", EntryUnit);
        lit.SetVector2("uSoftwareScreen", _size);
        lit.SetVector2("uSoftwareRange", new Vector2(camera.Near, camera.Far));
        lit.SetFloat("uPixelAngle", 2f / (camera.ProjectionMatrix.M22 * _size.Y));
    }

    /// <summary>Lights the pixels of the pass's next draw; the material and place are already set in <see cref="Lit"/>.</summary>
    public void Shade()
    {
        if (_next >= _entries.Count) return;
        var entry = _entries[_next++];
        if (entry.Room == 0) return;

        var lit = Lit;
        lit.Use();
        lit.SetInt("uEntry", entry.Header);
        lit.SetInt("uRecordRoom", entry.Room);
        BindGeometry(lit, entry);
        GL.BindImageTexture(0, _triangles, 0, false, 0, TextureAccess.ReadOnly, SizedInternalFormat.R32ui);
        GL.BindImageTexture(1, _depths, 0, false, 0, TextureAccess.ReadOnly, SizedInternalFormat.R32ui);
        GL.ActiveTexture(TextureUnit.Texture0 + EntryUnit);
        GL.BindTexture(TextureTarget.TextureBuffer, _entryTexture);
        GL.ActiveTexture(TextureUnit.Texture0);

        bool culling = GL.IsEnabled(EnableCap.CullFace);
        GL.Disable(EnableCap.CullFace);
        if (_vertexArray == 0) _vertexArray = GL.GenVertexArray();
        GL.BindVertexArray(_vertexArray);
        // Twice over with several samples a pixel: the nearest surface, then what shows beside it
        GL.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, _samples > 1 ? 2 : 1);
        GL.BindVertexArray(0);
        if (culling) GL.Enable(EnableCap.CullFace);
        Unbind();
    }

    private void BindGeometry(Shader shader, in Entry entry)
    {
        var streamed = entry.Mesh.Streamed;
        var (vertices, indices) = streamed != null
            ? (streamed.Streamer.Buffer, streamed.Streamer.Buffer)
            : (entry.Mesh.FullBuffers.Vertices, entry.Mesh.FullBuffers.Indices);
        shader.SetBool("uPacked", streamed != null);
        shader.SetInt("uRecordFirst", entry.FirstRecord);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, _records);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _copyBuffer);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, vertices);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 3, indices);
    }

    private static void Unbind()
    {
        for (int i = 0; i < 4; i++) GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, i, 0);
        for (int i = 0; i < 2; i++) GL.BindImageTexture(i, 0, 0, false, 0, TextureAccess.ReadOnly, SizedInternalFormat.R32ui);
    }

    private void SetSamples(Shader shader)
    {
        shader.SetInt("uSamples", _samples);
        shader.SetVector2i("uGrid", _grid);
        for (int i = 0; i < _samples; i++) shader.SetVector2i(PlaceNames[i], new Vector2i(_places[i * 2], _places[i * 2 + 1]));
    }

    private static readonly string[] PlaceNames = Enumerable.Range(0, MostSamples).Select(i => $"uPlaces[{i}]").ToArray();

    // 8 bytes a sample: made when something is first drawn this way
    private void MakeTargets()
    {
        if (_framebuffer != 0) return;
        GL.GetInteger(GetPName.DrawFramebufferBinding, out int bound);
        _framebuffer = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _framebuffer);
        _triangles = Target(FramebufferAttachment.ColorAttachment0);
        _depths = Target(FramebufferAttachment.ColorAttachment1);
        GL.DrawBuffers(2, new[] { DrawBuffersEnum.ColorAttachment0, DrawBuffersEnum.ColorAttachment1 });
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, bound);

        int Target(FramebufferAttachment attachment)
        {
            int texture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, texture);
            GL.TexStorage2D(TextureTarget2d.Texture2D, 1, SizedInternalFormat.R32ui, _size.X * _grid.X, _size.Y * _grid.Y);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, attachment, TextureTarget.Texture2D, texture, 0);
            GL.BindTexture(TextureTarget.Texture2D, 0);
            return texture;
        }
    }

    private void FreeTargets()
    {
        if (_framebuffer == 0) return;
        GL.DeleteFramebuffer(_framebuffer);
        GL.DeleteTexture(_triangles);
        GL.DeleteTexture(_depths);
        _framebuffer = _triangles = _depths = 0;
    }

    public void Dispose()
    {
        FreeTargets();
        _raster?.Dispose();
        _lit?.Dispose();
        foreach (int buffer in new[] { _records, _copyBuffer })
            if (buffer != 0) GL.DeleteBuffer(buffer);
        if (_entryTexture != 0) GL.DeleteTexture(_entryTexture);
        if (_vertexArray != 0) GL.DeleteVertexArray(_vertexArray);
    }
}
