using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Every enabled point and spot light of a scene in one tree of boxes, laid out for the lit shader: each pixel walks it and
/// skips the lights that cannot reach it, so the cost depends on the lights around the pixel, not on how many the scene has.
/// The tree is in world space: the main view, mirrors and probes all use the same one.
/// </summary>
/// <remarks>
/// Nodes are vec4s in depth-first order (read by lightTree in lit.frag). A branch: (box minimum, index after its subtree),
/// (box maximum, -1). A point light: (position, range), (colour, 0). A spot light: (position, range), (colour, 1 or
/// 2 + the side of its shadow tile), (direction, cos outer), (cos inner, corner of its shadow tile, tan of half the shadow's
/// field of view), then the shadow matrix (4 texels) if it has one. A point light with shadows: (position, range),
/// (colour, 3 + the side of its shadow tiles), then the corners of its six tiles (3 texels). Sides and corners are 0..1 of
/// the atlas.
/// </remarks>
internal sealed class LightTree
{
    /// <summary>
    /// Where a light's shadow maps are: tiles of side <paramref name="Size"/> of the atlas. A spot has one tile with a
    /// matrix, a point light the six corners in <paramref name="Faces"/>.
    /// </summary>
    internal readonly record struct LightShadow(float Size, Vector2 Corner, float TanHalf, Matrix4 Matrix, Vector2[]? Faces = null);

    private struct Item
    {
        public Light Light;
        public Vector3 Min, Max;
        public int Texels;
        public float Distance;   // from the viewer to where the light starts
    }

    private readonly List<Vector4> _texels = new();
    private Item[] _items = new Item[16];
    private float[] _distances = new float[16];
    private uint[] _codes = new uint[16];
    private int[] _order = new int[16];   // the lights along a curve through space
    private int _count;
    private IReadOnlyDictionary<Light, LightShadow>? _shadows;

    /// <summary>The nodes, for the GPU.</summary>
    public ReadOnlySpan<Vector4> Texels => CollectionsMarshal.AsSpan(_texels);

    /// <summary>Lights in the tree.</summary>
    public int Count => _count;

    /// <summary>Builds the tree. If it would not fit in <paramref name="maxTexels"/>, the lights farthest from the viewer are left out.</summary>
    public void Build(IReadOnlyList<PointLight> points, IReadOnlyList<SpotLight> spots,
        IReadOnlyDictionary<Light, LightShadow> shadows, Vector3 viewer, int maxTexels)
    {
        _count = 0;
        _texels.Clear();
        _shadows = shadows;
        if (_items.Length < points.Count + spots.Count)
        {
            _items = new Item[Math.Max(points.Count + spots.Count, _items.Length * 2)];
            _distances = new float[_items.Length];
            _codes = new uint[_items.Length];
            _order = new int[_items.Length];
        }

        int total = 0;
        foreach (var point in points)
            if (point.Enabled) Add(point, point.Position, point.Range, point.Position, point.Range, shadows.ContainsKey(point) ? 5 : 2);
        foreach (var spot in spots)
        {
            if (!spot.Enabled) continue;
            // The smallest sphere around the cone
            float angle = Math.Clamp(spot.OuterAngle, 0f, 180f) * MathUtil.Deg2Rad, cos = MathF.Cos(angle);
            var (center, radius) = angle >= MathF.PI / 2f ? (spot.Position, spot.Range)
                : angle > MathF.PI / 4f ? (spot.Position + spot.Direction * (cos * spot.Range), MathF.Sin(angle) * spot.Range)
                : (spot.Position + spot.Direction * (spot.Range / (2f * cos)), spot.Range / (2f * cos));
            Add(spot, center, radius, spot.Position, spot.Range, shadows.ContainsKey(spot) ? 8 : 4);
        }
        if (_count == 0) return;

        total += 2 * (_count - 1);   // the branches
        if (total > maxTexels)
        {
            for (int i = 0; i < _count; i++) _distances[i] = _items[i].Distance;
            Array.Sort(_distances, _items, 0, _count);
            while (_count > 0 && total > maxTexels) total -= _items[--_count].Texels + 2;
        }
        if (_count == 0) return;
        Sort();
        Write(0, _count, out _, out _);

        void Add(Light light, Vector3 center, float radius, Vector3 position, float range, int texels)
        {
            if (!(range > 0f) || !float.IsFinite(center.X + center.Y + center.Z + radius)) return;
            var reach = new Vector3(radius * 1.0001f + 1e-4f);
            _items[_count++] = new Item
            {
                Light = light, Min = center - reach, Max = center + reach, Texels = texels,
                Distance = (position - viewer).Length - range,
            };
            total += texels;
        }
    }

    /// <summary>
    /// Orders the lights along a Z-order curve, on which neighbours are close in space: halving that order again and again
    /// gives compact boxes for a single sort, cheap enough to do every frame while thousands of lights move.
    /// </summary>
    private void Sort()
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (int i = 0; i < _count; i++)
        {
            var center = (_items[i].Min + _items[i].Max) * 0.5f;
            low = Vector3.ComponentMin(low, center);
            high = Vector3.ComponentMax(high, center);
        }
        var size = high - low;
        float scale = 1023f / MathF.Max(MathF.Max(size.X, MathF.Max(size.Y, size.Z)), 1e-3f);
        for (int i = 0; i < _count; i++)
        {
            var cell = ((_items[i].Min + _items[i].Max) * 0.5f - low) * scale;
            _codes[i] = Spread(cell.X) | Spread(cell.Y) << 1 | Spread(cell.Z) << 2;
            _order[i] = i;
        }
        Array.Sort(_codes, _order, 0, _count);

        // The 10 bits of a coordinate, two zeros between each
        static uint Spread(float value)
        {
            uint v = (uint)Math.Clamp(value, 0f, 1023f);
            v = (v | v << 16) & 0x030000FF;
            v = (v | v << 8) & 0x0300F00F;
            v = (v | v << 4) & 0x030C30C3;
            return (v | v << 2) & 0x09249249;
        }
    }

    private void Write(int start, int count, out Vector3 min, out Vector3 max)
    {
        if (count == 1)
        {
            ref var item = ref _items[_order[start]];
            (min, max) = (item.Min, item.Max);
            WriteLight(item.Light);
            return;
        }

        int node = _texels.Count;
        _texels.Add(default);
        _texels.Add(default);
        Write(start, count / 2, out min, out max);
        Write(start + count / 2, count - count / 2, out var otherMin, out var otherMax);
        min = Vector3.ComponentMin(min, otherMin);
        max = Vector3.ComponentMax(max, otherMax);
        _texels[node] = new Vector4(min, _texels.Count);
        _texels[node + 1] = new Vector4(max, -1f);
    }

    private void WriteLight(Light light)
    {
        var color = MathUtil.ToLinear(light.Color) * light.Intensity;
        bool casts = _shadows!.TryGetValue(light, out var shadow);
        if (light is PointLight point)
        {
            _texels.Add(new Vector4(point.Position, point.Range));
            _texels.Add(new Vector4(color, casts ? 3f + shadow.Size : 0f));
            if (!casts) return;
            var faces = shadow.Faces!;
            for (int i = 0; i < 6; i += 2) _texels.Add(new Vector4(faces[i].X, faces[i].Y, faces[i + 1].X, faces[i + 1].Y));
            return;
        }

        var spot = (SpotLight)light;
        _texels.Add(new Vector4(spot.Position, spot.Range));
        _texels.Add(new Vector4(color, casts ? 2f + shadow.Size : 1f));
        _texels.Add(new Vector4(spot.Direction, MathF.Cos(spot.OuterAngle * MathUtil.Deg2Rad)));
        _texels.Add(new Vector4(MathF.Cos(spot.InnerAngle * MathUtil.Deg2Rad), shadow.Corner.X, shadow.Corner.Y, shadow.TanHalf));
        if (!casts) return;
        _texels.Add(shadow.Matrix.Row0);
        _texels.Add(shadow.Matrix.Row1);
        _texels.Add(shadow.Matrix.Row2);
        _texels.Add(shadow.Matrix.Row3);
    }
}

/// <summary>
/// The <see cref="LightTree"/> on the GPU: a texture with room for any number of lights, or, on GPUs without a texture unit to
/// spare (macOS), a uniform buffer, which holds about a thousand.
/// </summary>
internal sealed class LightBuffer : IDisposable
{
    private const int TextureWidth = 1024;   // the same in lit.frag
    private const int TextureUnitIndex = 18;
    private const int BlockBinding = 2;

    /// <summary>True when the tree is in a uniform buffer.</summary>
    private static bool InBlock => GraphicsApi.TextureUnits <= TextureUnitIndex;

    private static int BlockTexels
    {
        get
        {
            GL.GetInteger(GetPName.MaxUniformBlockSize, out int bytes);
            return Math.Min(bytes / Vector4.SizeInBytes, 4096);
        }
    }

    /// <summary>What the shaders must know, after their version line.</summary>
    internal static string Defines => InBlock ? $"#define LIGHT_BLOCK_TEXELS {BlockTexels}\n" : "";

    private readonly LightTree _tree = new();
    private readonly int _handle;
    private readonly int _capacity;
    private Vector4[] _uploaded = Array.Empty<Vector4>();
    private int _uploadedCount, _rows;

    public LightBuffer()
    {
        if (InBlock)
        {
            _capacity = BlockTexels;
            _handle = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.UniformBuffer, _handle);
            GL.BufferData(BufferTarget.UniformBuffer, _capacity * Vector4.SizeInBytes, IntPtr.Zero, BufferUsageHint.DynamicDraw);
            GL.BindBuffer(BufferTarget.UniformBuffer, 0);
        }
        else
        {
            GL.GetInteger(GetPName.MaxTextureSize, out int size);
            _capacity = TextureWidth * size;
            _handle = GL.GenTexture();
        }
    }

    /// <summary>Lights drawn this frame.</summary>
    public int Count => _tree.Count;

    /// <summary>Takes in the scene's lights as they are now. The GPU is only sent something if they changed.</summary>
    public void Update(Scene scene, IReadOnlyDictionary<Light, LightTree.LightShadow> shadows, Vector3 viewer)
    {
        _tree.Build(scene.PointLights, scene.SpotLights, shadows, viewer, _capacity);
        var texels = _tree.Texels;
        if (texels.Length == 0 || texels.SequenceEqual(_uploaded.AsSpan(0, _uploadedCount))) return;

        int rows = (texels.Length + TextureWidth - 1) / TextureWidth;
        if (_uploaded.Length < rows * TextureWidth) _uploaded = new Vector4[rows * TextureWidth];
        texels.CopyTo(_uploaded);
        _uploadedCount = texels.Length;
        if (InBlock)
        {
            GL.BindBuffer(BufferTarget.UniformBuffer, _handle);
            GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, texels.Length * Vector4.SizeInBytes, _uploaded);
            GL.BindBuffer(BufferTarget.UniformBuffer, 0);
            return;
        }

        GL.ActiveTexture(TextureUnit.Texture0 + TextureUnitIndex);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
        if (rows > _rows)
        {
            _rows = Math.Max(rows, _rows * 2);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, TextureWidth, _rows, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        }
        GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, TextureWidth, rows, PixelFormat.Rgba, PixelType.Float, _uploaded);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>Ties a newly built lit program's light block to its binding point.</summary>
    public static void BindBlock(Shader shader)
    {
        if (!InBlock) return;
        int index = GL.GetUniformBlockIndex(shader.Handle, "LightBlock");
        if (index >= 0) GL.UniformBlockBinding(shader.Handle, index, BlockBinding);
    }

    /// <summary>Points a lit program at the lights.</summary>
    public void SetUniforms(Shader shader)
    {
        shader.SetInt("uLightTexels", _tree.Texels.Length);
        if (InBlock)
        {
            GL.BindBufferBase(BufferRangeTarget.UniformBuffer, BlockBinding, _handle);
            return;
        }
        shader.SetInt("uLights", TextureUnitIndex);
        GL.ActiveTexture(TextureUnit.Texture0 + TextureUnitIndex);
        GL.BindTexture(TextureTarget.Texture2D, _handle);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    public void Dispose()
    {
        if (InBlock) GL.DeleteBuffer(_handle);
        else GL.DeleteTexture(_handle);
    }
}
