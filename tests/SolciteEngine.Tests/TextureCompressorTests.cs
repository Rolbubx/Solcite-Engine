using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SolciteEngine.Core;

namespace SolciteEngine.Tests;

public class TextureCompressorTests
{
    private static byte[] Gradient(int size)
    {
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int i = (y * size + x) * 4;
            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)(x * 2), (byte)(y * 2), 200, 255);
        }
        return rgba;
    }

    [Fact]
    public void WhatIsSavedIsReadBackAndADamagedFileIsRefused()
    {
        string file = Path.Combine(Directory.CreateTempSubdirectory("tex-cache-").FullName, "a.tex");
        var image = TextureCompressor.Encode(Gradient(96), 96, 96, srgb: true, normal: false);
        Assert.Equal(7, image.Levels.Length);   // 96, 48, 24, 12, 6, 3, 1
        TextureCompressor.Save(file, image);

        var read = TextureCompressor.TryLoad(file)!;
        Assert.Equal((image.Width, image.Height, image.Srgb, image.Normal), (read.Width, read.Height, read.Srgb, read.Normal));
        for (int i = 0; i < image.Levels.Length; i++) Assert.Equal(image.Levels[i], read.Levels[i]);

        File.WriteAllBytes(file, File.ReadAllBytes(file)[..^1]);
        Assert.Null(TextureCompressor.TryLoad(file));
    }

    [GlFact]
    public void TheGpuReadsTheCompressedPictureAsTheOriginal()
    {
        GLFWProvider.CheckForMainThread = false;
        using var window = new NativeWindow(new NativeWindowSettings
        {
            StartVisible = false, ClientSize = new Vector2i(16, 16), APIVersion = new Version(4, 3),
            Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible,
        });
        window.MakeCurrent();

        const int size = 128;
        var source = Gradient(size);
        foreach (bool normal in new[] { false, true })
        {
            using var texture = Texture.FromPixels(source, size, size, "test", srgb: !normal);
            texture.SetCompressed(TextureCompressor.Encode(source, size, size, srgb: !normal, normal));
            Assert.Equal(ErrorCode.NoError, GL.GetError());

            GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureCompressed, out int compressed);
            Assert.Equal(1, compressed);
            var read = new byte[size * size * 4];
            GL.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Rgba, PixelType.UnsignedByte, read);
            int channels = normal ? 2 : 3;
            for (int i = 0; i < read.Length; i += 4)
                for (int c = 0; c < channels; c++)
                    Assert.InRange(read[i + c] - source[i + c], -12, 12);
        }

        // The whole way: loaded from a file, encoded in the background, swapped in under the same handle
        string file = Path.Combine(Directory.CreateTempSubdirectory("tex-").FullName, "gradient.png");
        using (var bitmap = new SkiaSharp.SKBitmap(size, size))
        {
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++) bitmap.SetPixel(x, y, new SkiaSharp.SKColor((byte)(x * 2), (byte)(y * 2), 90));
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(file, png.ToArray());
        }
        var loaded = ModelCache.GetTexture(file);
        string kept = loaded.Compression!.GetAwaiter().GetResult()!;
        TextureCompressor.UploadReady();
        GL.BindTexture(TextureTarget.Texture2D, loaded.Handle);
        GL.GetTexLevelParameter(TextureTarget.Texture2D, 0, GetTextureParameter.TextureCompressed, out int isCompressed);
        Assert.Equal(1, isCompressed);
        Assert.NotNull(TextureCompressor.TryLoad(kept));
        File.Delete(kept);
        ModelCache.Clear();
    }
}
