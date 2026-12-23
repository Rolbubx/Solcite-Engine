// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Numerics;
using OpenTK.Graphics.OpenGL4;

namespace SolciteEngine.Core;

/// <summary>
/// Small copies of the scene's colour and glow textures in one array, so that a ray can read whichever belongs to what it met.
/// Linear light, repeated, with mipmaps. A copy is made once, on the GPU. Needs OpenGL 4.3.
/// </summary>
internal sealed class SurfaceTextures : IDisposable
{
    public const int Size = 128, Most = 256;

    /// <summary>What <see cref="LayerOf"/> gives for no texture, and for one there is no room for.</summary>
    public const int None = -1, NoRoom = -2;

    private const SizedInternalFormat Format = (SizedInternalFormat)All.R11fG11fB10f;
    private static readonly int Levels = (int)Math.Log2(Size) + 1;

    private readonly Shader _copy;
    private readonly Dictionary<Texture, int> _layers = new();
    private readonly HashSet<Texture> _used = new();
    private readonly List<(Texture Texture, int Layer)> _new = new();
    private int _capacity;

    public SurfaceTextures(string shaderDirectory) => _copy = Shader.Compute(Path.Combine(shaderDirectory, "surface_texture.comp"));

    public int Handle { get; private set; }

    /// <summary>Starts over with what is used.</summary>
    public void Begin() => _used.Clear();

    public int LayerOf(Texture? texture)
    {
        if (texture == null || texture.IsDisposed) return None;
        _used.Add(texture);
        if (_layers.TryGetValue(texture, out int layer)) return layer;
        if (_layers.Count == Most) return NoRoom;
        layer = _layers.Count;
        _layers[texture] = layer;
        _new.Add((texture, layer));
        return layer;
    }

    /// <summary>True if textures that nothing used since <see cref="Begin"/> were in the way of others: ask for all layers again.</summary>
    public bool MakeRoom()
    {
        if (_layers.Count < Most || _used.Count <= Most && _used.All(_layers.ContainsKey)) return false;
        if (_layers.Keys.All(_used.Contains)) return false;   // too many at once: the last ones stay without
        Clear();
        return true;
    }

    public void Clear()
    {
        _layers.Clear();
        _new.Clear();
    }

    /// <summary>Copies what is new.</summary>
    public void Update()
    {
        if (_new.Count == 0) return;
        Reserve(_layers.Count);
        _copy.Use();
        _copy.SetInt("uFrom", 0);
        GL.BindImageTexture(0, Handle, 0, true, 0, TextureAccess.WriteOnly, Format);
        foreach (var (texture, layer) in _new)
        {
            if (texture.IsDisposed) continue;
            texture.Bind(TextureUnit.Texture0);
            _copy.SetInt("uLayer", layer);
            // Sixteen samples per texel, from the level where they lie next to each other
            _copy.SetFloat("uLevel", MathF.Max(MathF.Log2(MathF.Max(texture.Width, texture.Height) / (Size * 4f)), 0f));
            GL.DispatchCompute(Size / 8, Size / 8, 1);
        }
        GL.BindImageTexture(0, 0, 0, true, 0, TextureAccess.WriteOnly, Format);
        GL.MemoryBarrier(MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.TextureUpdateBarrierBit | MemoryBarrierFlags.FramebufferBarrierBit);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.BindTexture(TextureTarget.Texture2DArray, Handle);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2DArray);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        _new.Clear();
    }

    private void Reserve(int layers)
    {
        if (layers <= _capacity) return;
        int capacity = Math.Clamp((int)BitOperations.RoundUpToPowerOf2((uint)layers), 8, Most), texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2DArray, texture);
        GL.TexStorage3D(TextureTarget3d.Texture2DArray, Levels, Format, Size, Size, capacity);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        if (Handle != 0)
        {
            GL.CopyImageSubData(Handle, ImageTarget.Texture2DArray, 0, 0, 0, 0, texture, ImageTarget.Texture2DArray, 0, 0, 0, 0, Size, Size, _capacity);
            GL.DeleteTexture(Handle);
        }
        (Handle, _capacity) = (texture, capacity);
    }

    public void Dispose()
    {
        _copy.Dispose();
        if (Handle != 0) GL.DeleteTexture(Handle);
        Handle = 0;
    }
}
