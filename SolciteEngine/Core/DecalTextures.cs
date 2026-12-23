using OpenTK.Graphics.OpenGL4;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Every decal image in one texture array, so the lit shader reads them all through a single texture unit. Each image is
/// scaled (on the GPU, from its closest mip level) into a square layer of the same size. Colour images keep their sRGB
/// values (the shader decodes them), normal maps are stored as they are. The array is rebuilt only when a decal asks
/// for an image it does not hold yet.
/// </summary>
internal sealed class DecalTextures : IDisposable
{
    /// <summary>The most images the array holds (colour and normal maps together).</summary>
    public const int MaxLayers = 32;

    private readonly Dictionary<string, int> _layers = new(StringComparer.OrdinalIgnoreCase);   // "c:" / "n:" + path
    private readonly HashSet<string> _wanted = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private int _readFbo, _drawFbo;
    private bool _full;

    /// <summary>The GL texture array (0 until a decal has an image).</summary>
    public int Handle { get; private set; }

    /// <summary>Width and height of every layer.</summary>
    public int Size { get; private set; }

    private static string Key(string path, bool normal) => (normal ? "n:" : "c:") + path.Trim();

    /// <summary>Starts collecting the images this frame's decals use.</summary>
    public void Begin() => _wanted.Clear();

    /// <summary>Notes that a decal uses this image (nothing for an empty path).</summary>
    public void Want(string path, bool normal)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var key = Key(path, normal);
        if (!_missing.Contains(key)) _wanted.Add(key);
    }

    /// <summary>The layer that holds this image, or -1 (no image, not found, or no room left).</summary>
    public int Layer(string path, bool normal) =>
        !string.IsNullOrWhiteSpace(path) && _layers.TryGetValue(Key(path, normal), out int layer) ? layer : -1;

    /// <summary>Rebuilds the array if a wanted image is not in it yet. Call between <see cref="Begin"/>/<see cref="Want"/> and <see cref="Layer"/>.</summary>
    public void Update()
    {
        bool complete = true;
        foreach (var key in _wanted)
            if (!_layers.ContainsKey(key)) { complete = false; break; }
        if (complete) return;
        // Full, and every image in it still in use: nothing could make room, so do not rebuild every frame.
        if (_layers.Count >= MaxLayers && _layers.Keys.All(_wanted.Contains)) return;

        // Keep only what this frame uses (images of deleted decals drop out), in a stable order.
        var keys = _wanted.Where(k => File.Exists(ModelCache.ResolvePath(k[2..])) || Missing(k))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        if (keys.Count > MaxLayers)
        {
            if (!_full) Log.Warn($"Decals use {keys.Count} images; only {MaxLayers} fit, the rest show as plain rectangles.");
            _full = true;
            keys.RemoveRange(MaxLayers, keys.Count - MaxLayers);
        }
        Rebuild(keys);
    }

    /// <summary>Remembers (and reports once) an image that cannot be found; always false, for use in a filter.</summary>
    private bool Missing(string key)
    {
        if (_missing.Add(key)) Log.Warn($"Decal image '{key[2..]}' not found; the decal shows as a plain rectangle.");
        return false;
    }

    private void Rebuild(List<string> keys)
    {
        _layers.Clear();
        if (Handle != 0) GL.DeleteTexture(Handle);
        Handle = 0;
        if (keys.Count == 0) return;

        Size = keys.Count <= 8 ? 1024 : 512;   // sharp while there are few, lighter when there are many
        Handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2DArray, Handle);
        GL.TexImage3D(TextureTarget.Texture2DArray, 0, PixelInternalFormat.Rgba8, Size, Size, keys.Count, 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);

        // Copy each image in with a filtered blit, from the mip level closest to the layer size (no aliasing when shrinking).
        GL.GetInteger(GetPName.ReadFramebufferBinding, out int oldRead);
        GL.GetInteger(GetPName.DrawFramebufferBinding, out int oldDraw);
        bool scissor = GL.IsEnabled(EnableCap.ScissorTest);
        GL.Disable(EnableCap.ScissorTest);
        if (_readFbo == 0) _readFbo = GL.GenFramebuffer();
        if (_drawFbo == 0) _drawFbo = GL.GenFramebuffer();

        int layer = 0;
        foreach (var key in keys)
        {
            Texture source;   // its own uncompressed copy: a compressed texture cannot be blitted from
            try
            {
                // Loaded as plain RGBA8 in both cases: no sRGB conversion on the copy, the shader decodes colour layers.
                source = Texture.FromFile(ModelCache.ResolvePath(key[2..]), srgb: false);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException)
            {
                Log.Warn($"Decal image '{key[2..]}' could not be loaded: {e.Message}");
                _missing.Add(key);
                continue;
            }

            int level = 0;
            while ((source.Width >> (level + 1)) >= Size && (source.Height >> (level + 1)) >= Size) level++;
            int w = Math.Max(1, source.Width >> level), h = Math.Max(1, source.Height >> level);

            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _readFbo);
            GL.FramebufferTexture2D(FramebufferTarget.ReadFramebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, source.Handle, level);
            GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _drawFbo);
            GL.FramebufferTextureLayer(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0, Handle, 0, layer);
            GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
            GL.BlitFramebuffer(0, 0, w, h, 0, 0, Size, Size, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
            _layers[key] = layer++;
            source.Dispose();
        }

        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, oldRead);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, oldDraw);
        if (scissor) GL.Enable(EnableCap.ScissorTest);

        GL.BindTexture(TextureTarget.Texture2DArray, Handle);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2DArray);
        const TextureParameterName maxAnisotropy = (TextureParameterName)0x84FE;   // GL_TEXTURE_MAX_ANISOTROPY
        GL.GetFloat((GetPName)0x84FF, out float supported);
        if (supported > 1f) GL.TexParameter(TextureTarget.Texture2DArray, maxAnisotropy, Math.Min(8f, supported));
        GL.BindTexture(TextureTarget.Texture2DArray, 0);
        Log.Info($"Decal images: {layer} layer(s) of {Size}x{Size}.");
    }

    public void Dispose()
    {
        if (Handle != 0) GL.DeleteTexture(Handle);
        if (_readFbo != 0) GL.DeleteFramebuffer(_readFbo);
        if (_drawFbo != 0) GL.DeleteFramebuffer(_drawFbo);
        Handle = _readFbo = _drawFbo = 0;
    }
}
