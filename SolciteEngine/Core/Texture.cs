using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using StbImageSharp;

namespace SolciteEngine.Core;

/// <summary>2D texture with mipmaps and configurable wrap/filter.</summary>
public sealed class Texture : IDisposable
{
    private bool _disposed;

    public int Handle { get; }
    public int Width { get; }
    public int Height { get; }
    public string Path { get; }

    /// <summary>Where this texture came from, as C# code that recreates it (e.g. "Texture.Checkerboard(...)"); null if unknown.</summary>
    public string? Origin { get; set; }

    internal bool IsDisposed => _disposed;

    /// <summary>The opacity (0..1) of the most see-through pixel; 1 when unknown to have any.</summary>
    internal float LeastAlpha { get; private init; } = 1f;

    /// <summary>The background compression of this texture, giving the file it is kept in; null if it is not compressed.</summary>
    internal Task<string?>? Compression { get; set; }

    private Texture(int handle, int width, int height, string path)
    {
        Handle = handle;
        Width = width;
        Height = height;
        Path = path;
    }

    /// <summary>
    /// Loads an image file. Colour textures should use <paramref name="srgb"/> = true,
    /// data textures (normal, specular) false.
    /// </summary>
    public static Texture FromFile(string path, bool srgb = true,
        TextureWrapMode wrap = TextureWrapMode.Repeat,
        TextureMinFilter minFilter = TextureMinFilter.LinearMipmapLinear,
        TextureMagFilter magFilter = TextureMagFilter.Linear)
    {
        var (rgba, width, height) = Decode(path);
        return FromPixels(rgba, width, height, path, srgb, wrap, minFilter, magFilter);
    }

    /// <summary>An image file as RGBA8 pixels, first row at the bottom.</summary>
    internal static (byte[] rgba, int width, int height) Decode(string path)
    {
        StbImage.stbi_set_flip_vertically_on_load(1); // GL's v axis points up
        using var stream = File.OpenRead(path);
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        return (image.Data, image.Width, image.Height);
    }

    /// <summary>Creates a texture from tightly packed RGBA8 pixels.</summary>
    public static Texture FromPixels(byte[] rgba, int width, int height, string name = "<memory>", bool srgb = true,
        TextureWrapMode wrap = TextureWrapMode.Repeat,
        TextureMinFilter minFilter = TextureMinFilter.LinearMipmapLinear,
        TextureMagFilter magFilter = TextureMagFilter.Linear)
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        GL.TexImage2D(TextureTarget.Texture2D, 0,
            srgb ? PixelInternalFormat.Srgb8Alpha8 : PixelInternalFormat.Rgba8,
            width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, rgba);

        var texture = new Texture(handle, width, height, name) { LeastAlpha = LeastAlphaOf(rgba) };
        texture.SetWrap(wrap);
        texture.SetFilter(minFilter, magFilter);
        GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        return texture;
    }

    private static float LeastAlphaOf(byte[] rgba)
    {
        uint least = 0xFF000000u;   // alpha is the highest byte
        foreach (uint pixel in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(rgba))
            if (pixel < least) least = pixel;
        return (least >> 24) / 255f;
    }

    /// <summary>Replaces the pixels with their block-compressed form, under the same handle (see <see cref="TextureCompressor"/>).</summary>
    internal void SetCompressed(TextureCompressor.Image image)
    {
        if (image.Width != Width || image.Height != Height) return;
        var format = image.Normal ? InternalFormat.CompressedRgRgtc2
            : image.Srgb ? InternalFormat.CompressedSrgbAlphaBptcUnorm
            : InternalFormat.CompressedRgbaBptcUnorm;
        GL.BindTexture(TextureTarget.Texture2D, Handle);
        for (int i = 0; i < image.Levels.Length; i++)
            GL.CompressedTexImage2D(TextureTarget.Texture2D, i, format, Math.Max(1, Width >> i), Math.Max(1, Height >> i), 0,
                image.Levels[i].Length, image.Levels[i]);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, image.Levels.Length - 1);
        // A custom shader reading a BC5 normal map itself gets a flat-ish Z rather than 0
        if (image.Normal) GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureSwizzleB, (int)All.One);
    }

    /// <summary>A lookup table (see <see cref="ColorLut"/>): float RGB, first row at v = 0, no mipmaps, clamped.</summary>
    internal static Texture FromLut(float[] rgb, int width, int height, string name)
    {
        int handle = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, handle);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgb16f, width, height, 0, PixelFormat.Rgb, PixelType.Float, rgb);

        var texture = new Texture(handle, width, height, name);
        texture.SetWrap(TextureWrapMode.ClampToEdge);
        texture.SetFilter(TextureMinFilter.Linear, TextureMagFilter.Linear);
        return texture;
    }

    /// <summary>Procedural two-colour checkerboard, handy as a placeholder.</summary>
    public static Texture Checkerboard(int size = 256, int cells = 8,
        (byte r, byte g, byte b) a = default, (byte r, byte g, byte b) b = default)
    {
        if (a == default) a = (230, 230, 230);
        if (b == default) b = (70, 70, 80);

        var pixels = new byte[size * size * 4];
        int cellSize = Math.Max(1, size / cells);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var c = ((x / cellSize) + (y / cellSize)) % 2 == 0 ? a : b;
            int i = (y * size + x) * 4;
            pixels[i] = c.r;
            pixels[i + 1] = c.g;
            pixels[i + 2] = c.b;
            pixels[i + 3] = 255;
        }
        var texture = FromPixels(pixels, size, size, "<checkerboard>");
        texture.Origin = $"Texture.Checkerboard({size}, {cells}, ({a.r}, {a.g}, {a.b}), ({b.r}, {b.g}, {b.b}))";
        return texture;
    }

    public void SetWrap(TextureWrapMode wrap)
    {
        GL.BindTexture(TextureTarget.Texture2D, Handle);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)wrap);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)wrap);
    }

    public void SetFilter(TextureMinFilter min, TextureMagFilter mag)
    {
        GL.BindTexture(TextureTarget.Texture2D, Handle);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)min);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)mag);
    }

    public void Bind(TextureUnit unit)
    {
        GL.ActiveTexture(unit);
        GL.BindTexture(TextureTarget.Texture2D, Handle);
    }

    /// <summary>
    /// Anisotropic filtering: keeps the texture sharp when seen at a grazing angle (a floor or water far away).
    /// Clamped to what the GPU supports; does nothing where it is not available.
    /// </summary>
    public void SetMaxAnisotropy(float level)
    {
        const TextureParameterName maxAnisotropy = (TextureParameterName)0x84FE;   // GL_TEXTURE_MAX_ANISOTROPY
        const GetPName maxSupported = (GetPName)0x84FF;                             // GL_MAX_TEXTURE_MAX_ANISOTROPY
        GL.GetFloat(maxSupported, out float supported);   // stays 0 if the GPU does not know it
        if (supported <= 1f) return;

        GL.BindTexture(TextureTarget.Texture2D, Handle);
        GL.TexParameter(TextureTarget.Texture2D, maxAnisotropy, Math.Clamp(level, 1f, supported));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GL.DeleteTexture(Handle);
    }
}
