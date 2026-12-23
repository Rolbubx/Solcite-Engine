using SkiaSharp;

namespace SolciteEngine.Editor.Export;

/// <summary>Turns a picture into what the game ships as its icon: a Windows <c>.ico</c> (for the exe) and a window-icon png.</summary>
public static class IconWriter
{
    /// <summary>Sizes inside the .ico: the small ones Explorer and the taskbar use, up to 256.</summary>
    public static readonly int[] Sizes = { 16, 32, 48, 64, 128, 256 };

    /// <summary>The picture fitted (kept in proportion, transparent borders) into a square of <paramref name="size"/> pixels, as png bytes.</summary>
    public static byte[] SquarePng(SKImage source, int size)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        float scale = MathF.Min((float)size / source.Width, (float)size / source.Height);
        float w = source.Width * scale, h = source.Height * scale;
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(source, new SKRect((size - w) / 2f, (size - h) / 2f, (size + w) / 2f, (size + h) / 2f),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>An .ico holding <see cref="Sizes"/> pngs (the format Windows Vista and later read).</summary>
    public static byte[] Ico(SKImage source)
    {
        var images = Sizes.Select(s => (size: s, png: SquarePng(source, s))).ToList();
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((short)0);               // reserved
        w.Write((short)1);               // type: icon
        w.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size));   // 0 means 256
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);            // palette
            w.Write((byte)0);
            w.Write((short)1);           // colour planes
            w.Write((short)32);          // bits per pixel
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) w.Write(png);
        w.Flush();
        return stream.ToArray();
    }
}
