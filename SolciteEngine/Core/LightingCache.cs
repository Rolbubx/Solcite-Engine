// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// SAAIL's lighting cache: the light leaving the surfaces around the camera, whichever way it looks, for rays that hit them.
/// Cells of a quarter of the distance between two probes, one level per grid. Each keeps what the surfaces in it look like
/// and the light they send out, apart for the six ways they can face, like the voxel lighting of Lumen's first version
/// (Wright, SIGGRAPH 2021). Two steps: where something changed or came into reach the objects are drawn into the cells; and
/// every frame a part of all cells is lit again. Needs OpenGL 4.3. Shaders read it through cache.glsl.
/// </summary>
internal sealed class LightingCache : IDisposable
{
    /// <summary>Cells along a side of a brick, which is as wide as the probes are apart. The same in cache.glsl (CACHE_SIDE).</summary>
    public const int Side = 4;

    /// <summary>Frames in which every surface is lit again.</summary>
    public const int Round = 10;

    private const int LookInterval = 4;    // frames between two looks at what changed
    private const int Faces = 6;
    private const int SumInts = 11;        // per face, in cache_surfaces.frag
    private const int BrickInts = Side * Side * Side * Faces * SumInts;
    private const int PixelsPerCell = 4;   // when objects are drawn into the cells
    private const int MostAtOnce = 1024;   // bricks: their sums take 17 MB

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBrick
    {
        public Vector4i At, Place;
    }

    private readonly FieldBricks _bricks = new();
    private readonly SurfaceBodies _bodies = new();
    private readonly Shader _surfaces, _resolve, _light;
    private readonly int _sums = GL.GenBuffer(), _slots = GL.GenBuffer(), _list = GL.GenBuffer(), _target = GL.GenFramebuffer();
    private readonly List<FieldBricks.Brick> _taken = new();
    private readonly List<GpuBrick> _gpuBricks = new();
    private readonly HashSet<FieldBricks.Brick> _lit = new();
    private int[] _slotOf = Array.Empty<int>();
    private int _albedo, _emission, _surface, _radiance;
    private int _unsunned;   // the light that arrives, without the sun's; 0 = not kept
    private int _frame, _next, _sumBricks;
    private float _spacing;

    public LightingCache(string shaderDirectory)
    {
        _surfaces = Shader.WithGeometry(Path.Combine(shaderDirectory, "cache_surfaces"));
        _resolve = Shader.Compute(Path.Combine(shaderDirectory, "cache_resolve.comp"));
        _light = Shader.Compute(Path.Combine(shaderDirectory, "cache_light.comp"));
        LightBuffer.BindBlock(_light);
    }

    /// <summary>Bricks whose surfaces still have to be drawn.</summary>
    public int Pending => _bricks.DirtyCount;

    /// <summary>Those of them that show another place's surfaces.</summary>
    public int Entering => _bricks.EnteringCount;

    /// <summary>Bricks drawn, and lit, by the last <see cref="Update"/>.</summary>
    public (int Drawn, int Lit) Done { get; private set; }

    /// <summary>Forgets everything (another scene).</summary>
    public void Reset()
    {
        _bodies.Clear();
        _spacing = 0f;
        _frame = 0;
    }

    /// <summary>
    /// Brings the cache up to date: at most <paramref name="most"/> bricks drawn, those and a part of the others lit; or
    /// everything if <paramref name="fill"/>. <paramref name="setLights"/> gives the shader the lights, sky and probes.
    /// <paramref name="keepUnsunned"/>: also keep what <see cref="SetUnsunned"/> hands out.
    /// </summary>
    public void Update(SaailGrids grids, GlobalField field, Vector3 eye, IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains,
        int most, bool fill, bool keepUnsunned, Action<Shader> setLights)
    {
        if (_radiance == 0 || _bricks.Counts != grids.Counts || _spacing != grids.Spacing(0))
        {
            CreateTextures(grids.Counts);
            _bricks.Reset(grids.Counts);
            _next = 0;   // a smaller grid has fewer bricks: the old position may be past the last one
            _spacing = grids.Spacing(0);
        }
        if (keepUnsunned != (_unsunned != 0))
        {
            if (keepUnsunned) Clear(_unsunned = Create(SizeOf(grids.Counts), SizedInternalFormat.Rgba16f), grids.Counts);
            else
            {
                GL.DeleteTexture(_unsunned);
                _unsunned = 0;
            }
        }
        for (int level = 0; level < SaailGrids.Levels; level++) _bricks.Follow(level, grids.Origin(level));
        if (_frame++ % LookInterval == 0 || fill)
        {
            _bodies.Look(objects, terrains);
            foreach (var box in _bodies.Changes)
                for (int level = 0; level < SaailGrids.Levels; level++)
                    _bricks.Mark(box, level, grids.Spacing(level), grids.Origin(level), reach: grids.Spacing(level) * 0.02f);
        }

        _lit.Clear();
        int drawn = 0;
        while (_bricks.DirtyCount > 0 && (fill || drawn == 0))
        {
            _bricks.Take(eye, grids.Spacing, Math.Min(fill ? MostAtOnce : most, MostAtOnce), _taken);
            drawn += _taken.Count;
            DrawSurfaces(grids);
            _lit.UnionWith(_taken);   // lit in the same frame: another place's light, or none, must not show
        }

        int total = _bricks.Total;
        int step = StepThrough(total);
        for (int i = fill ? total : (total + Round - 1) / Round; i > 0; i--)
        {
            _lit.Add(_bricks.BrickAt(_next));
            _next = (_next + step) % total;
        }
        Light(grids, field, setLights);
        Done = (drawn, _lit.Count);
    }

    /// <summary>A step that visits all of <paramref name="total"/> places, neighbours in different frames.</summary>
    internal static int StepThrough(int total)
    {
        int step = Math.Max((int)(total * 0.618034), 1);
        while (Gcd(step, total) != 1) step++;
        return step;
        static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
    }

    private void CreateTextures(Vector3i counts)
    {
        DeleteTextures();
        var size = SizeOf(counts);
        _albedo = Create(size, SizedInternalFormat.Rgba8);
        _emission = Create(size, (SizedInternalFormat)All.R11fG11fB10f);
        _surface = Create(size, (SizedInternalFormat)All.Rgba8Snorm);
        _radiance = Create(size, SizedInternalFormat.Rgba16f);

        foreach (int texture in new[] { _albedo, _radiance }) Clear(texture, counts);
    }

    private static Vector3i SizeOf(Vector3i counts) => new(counts.X * Side, counts.Y * Side * SaailGrids.Levels, counts.Z * Side * Faces);

    /// <summary>No surface and no light anywhere yet, layer by layer.</summary>
    private void Clear(int texture, Vector3i counts)
    {
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _target);
        GL.Disable(EnableCap.ScissorTest);
        GL.ColorMask(true, true, true, true);
        GL.ClearColor(0f, 0f, 0f, 0f);
        for (int z = 0; z < SizeOf(counts).Z; z++)
        {
            GL.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, texture, 0, z);
            GL.Clear(ClearBufferMask.ColorBufferBit);
        }
        GL.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, 0, 0, 0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private static int Create(Vector3i size, SizedInternalFormat format)
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture3D, texture);
        GL.TexStorage3D(TextureTarget3d.Texture3D, 1, format, size.X, size.Y, size.Z);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.BindTexture(TextureTarget.Texture3D, 0);
        return texture;
    }

    // ---- what the surfaces look like -------------------------------------------------------------

    /// <summary>Draws the objects in the bricks just taken into their cells.</summary>
    private void DrawSurfaces(SaailGrids grids)
    {
        var counts = grids.Counts;
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _target);   // no picture: the pixels go into a buffer
        int cells = Side * Math.Max(counts.X, Math.Max(counts.Y, counts.Z));
        int pixels = cells * PixelsPerCell;
        GL.FramebufferParameter(FramebufferTarget.Framebuffer, FramebufferDefaultParameter.FramebufferDefaultWidth, pixels);
        GL.FramebufferParameter(FramebufferTarget.Framebuffer, FramebufferDefaultParameter.FramebufferDefaultHeight, pixels);
        GL.Viewport(0, 0, pixels, pixels);
        GL.Disable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);

        for (int level = 0; level < SaailGrids.Levels; level++)
        {
            var origin = grids.Origin(level);
            float spacing = grids.Spacing(level);
            _gpuBricks.Clear();
            if (_slotOf.Length != grids.PerLevel) _slotOf = new int[grids.PerLevel];
            Array.Fill(_slotOf, -1);
            foreach (var brick in _taken)
            {
                if (brick.Level != level) continue;
                _slotOf[IndexOf(brick.At - origin)] = _gpuBricks.Count;
                AddBrick(brick);
            }
            if (_gpuBricks.Count == 0) continue;

            ClearSums(_gpuBricks.Count);
            Send(_slots, _slotOf);
            Send(_list, _gpuBricks.ToArray());
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, _sums);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _slots);
            _surfaces.Use();
            _surfaces.SetInt("uDiffuseMap", 0);
            _surfaces.SetInt("uEmissiveMap", 15);
            _surfaces.SetVector3("uCacheMin", ((Vector3)origin - new Vector3(0.5f)) * spacing);
            _surfaces.SetFloat("uCacheWidth", cells * spacing / Side);
            _surfaces.SetFloat("uCacheCell", spacing / Side);
            _surfaces.SetVector3i("uCacheCounts", counts);
            foreach (var (obj, bounds) in _bodies.Bodies)
            {
                var size = bounds.Size;
                if (MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < spacing / FieldBricks.Side) continue;   // not in the field either
                if (IsTaken(bounds, spacing, origin, counts)) obj.DrawSurfaces(_surfaces, spacing / Side * 0.25f);
            }
            GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit);

            _resolve.Use();
            _resolve.SetVector3i("uCacheCounts", counts);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _list);
            GL.BindImageTexture(0, _albedo, 0, true, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba8);
            GL.BindImageTexture(1, _emission, 0, true, 0, TextureAccess.WriteOnly, (SizedInternalFormat)All.R11fG11fB10f);
            GL.BindImageTexture(2, _surface, 0, true, 0, TextureAccess.WriteOnly, (SizedInternalFormat)All.Rgba8Snorm);
            GL.DispatchCompute(_gpuBricks.Count, 1, 1);
            GL.MemoryBarrier(MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.BufferUpdateBarrierBit);
        }
        for (int i = 0; i < 2; i++) GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, i, 0);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Enable(EnableCap.DepthTest);

        int IndexOf(Vector3i at) => at.X + counts.X * (at.Y + counts.Y * at.Z);

        bool IsTaken(Aabb box, float spacing, Vector3i origin, Vector3i counts)
        {
            var (first, last) = FieldBricks.Reached(box, spacing, origin, counts, spacing * 0.02f);
            for (int z = first.Z; z <= last.Z; z++)
                for (int y = first.Y; y <= last.Y; y++)
                    for (int x = first.X; x <= last.X; x++)
                        if (_slotOf[IndexOf(new Vector3i(x, y, z) - origin)] >= 0) return true;
            return false;
        }
    }

    private void ClearSums(int bricks)
    {
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _sums);
        if (_sumBricks < bricks)
        {
            _sumBricks = Math.Min(Math.Max(bricks, _sumBricks * 2), MostAtOnce);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, _sumBricks * BrickInts * sizeof(int), IntPtr.Zero, BufferUsageHint.DynamicCopy);
        }
        GL.ClearBufferSubData(BufferTarget.ShaderStorageBuffer, PixelInternalFormat.R32i, IntPtr.Zero, bricks * BrickInts * sizeof(int),
            PixelFormat.RedInteger, PixelType.Int, IntPtr.Zero);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    private void AddBrick(FieldBricks.Brick brick) =>
        _gpuBricks.Add(new GpuBrick { At = new Vector4i(brick.At, brick.Level), Place = new Vector4i(_bricks.Wrapped(brick.At), 0) });

    // ---- the light they send out -----------------------------------------------------------------

    private void Light(SaailGrids grids, GlobalField field, Action<Shader> setLights)
    {
        _gpuBricks.Clear();
        foreach (var brick in _lit) AddBrick(brick);
        Send(_list, _gpuBricks.ToArray());

        _light.Use();
        setLights(_light);
        field.SetUniforms(_light, grids, 0);
        Bind(_light, "uAlbedo", _albedo, 3);
        Bind(_light, "uEmission", _emission, 4);
        Bind(_light, "uSurface", _surface, 6);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _list);
        GL.BindImageTexture(0, _radiance, 0, true, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba16f);
        _light.SetBool("uKeepUnsunned", _unsunned != 0);
        if (_unsunned != 0) GL.BindImageTexture(1, _unsunned, 0, true, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba16f);
        GL.DispatchCompute(_gpuBricks.Count, 1, 1);
        GL.MemoryBarrier(MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.ShaderImageAccessBarrierBit);
        for (int i = 0; i < 3; i++) GL.BindImageTexture(i, 0, 0, true, 0, TextureAccess.WriteOnly, SizedInternalFormat.Rgba16f);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, 0);
    }

    private static void Bind(Shader shader, string name, int texture, int unit)
    {
        shader.SetInt(name, unit);
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(TextureTarget.Texture3D, texture);
    }

    /// <summary>What cache.glsl reads, besides what <see cref="GlobalField.SetUniforms"/> sets.</summary>
    public void SetUniforms(Shader shader, int unit)
    {
        Bind(shader, "uCache", _radiance, unit);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>The light that falls on the surfaces without the sun's, for ASAIL: cacheRead(uUnsunned, ...).</summary>
    public void SetUnsunned(Shader shader, int unit)
    {
        Bind(shader, "uUnsunned", _unsunned, unit);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    private static void Send<T>(int buffer, T[] data) where T : unmanaged
    {
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, data.Length * Marshal.SizeOf<T>(), data, BufferUsageHint.StreamDraw);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    private void DeleteTextures()
    {
        foreach (int texture in new[] { _albedo, _emission, _surface, _radiance, _unsunned })
            if (texture != 0) GL.DeleteTexture(texture);
        _unsunned = 0;
    }

    public void Dispose()
    {
        _surfaces.Dispose();
        _resolve.Dispose();
        _light.Dispose();
        DeleteTextures();
        foreach (int buffer in new[] { _sums, _slots, _list }) GL.DeleteBuffer(buffer);
        GL.DeleteFramebuffer(_target);
    }
}
