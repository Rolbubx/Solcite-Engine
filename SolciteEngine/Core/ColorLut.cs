using System.Globalization;
using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using StbImageSharp;

namespace SolciteEngine.Core;

/// <summary>
/// A colour lookup table (LUT): for every input colour, the colour to show instead. Read from a <c>.cube</c> file
/// (DaVinci Resolve, Photoshop, most grading tools) or from a strip image (N squares of N x N side by side, e.g.
/// 256 x 16 or 1024 x 32: red to the right, green downwards, blue from square to square).
/// </summary>
public sealed class ColorLut
{
    public const int MinSize = 2;

    /// <summary>The strip is Size² pixels wide, and every OpenGL 4.1 GPU takes textures up to 16384.</summary>
    public const int MaxSize = 128;

    private ColorLut(int size, float[] data)
    {
        Size = size;
        Data = data;
    }

    /// <summary>Steps per channel (N).</summary>
    public int Size { get; }

    /// <summary>The table as a strip of N*N x N RGB pixels, top row (green = 0) first.</summary>
    public float[] Data { get; }

    /// <summary>The output colour stored for the grid point (r, g, b), each 0..Size-1.</summary>
    public (float R, float G, float B) this[int r, int g, int b]
    {
        get
        {
            int i = Index(Size, r, g, b);
            return (Data[i], Data[i + 1], Data[i + 2]);
        }
    }

    private static int Index(int size, int r, int g, int b) => (g * size * size + b * size + r) * 3;

    /// <summary>The table that changes nothing.</summary>
    public static ColorLut Identity(int size = 2)
    {
        var data = new float[size * size * size * 3];
        for (int b = 0; b < size; b++)
        for (int g = 0; g < size; g++)
        for (int r = 0; r < size; r++)
        {
            int i = Index(size, r, g, b);
            data[i] = r / (size - 1f);
            data[i + 1] = g / (size - 1f);
            data[i + 2] = b / (size - 1f);
        }
        return new ColorLut(size, data);
    }

    /// <summary>Reads a .cube file or a strip image. Throws <see cref="InvalidDataException"/> if it is not a usable LUT.</summary>
    public static ColorLut Load(string path)
    {
        if (System.IO.Path.GetExtension(path).Equals(".cube", StringComparison.OrdinalIgnoreCase))
            return ParseCube(File.ReadLines(path));

        StbImage.stbi_set_flip_vertically_on_load(0); // the first row of a strip is green = 0
        using var stream = File.OpenRead(path);
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlue);
        return FromStrip(image.Data, image.Width, image.Height);
    }

    /// <summary>A LUT from the RGB8 pixels of a strip image, top row first.</summary>
    public static ColorLut FromStrip(byte[] rgb, int width, int height)
    {
        if (height < MinSize || height > MaxSize || width != height * height)
            throw new InvalidDataException($"a LUT image must be N*N x N pixels, such as 256 x 16 or 1024 x 32 (this one is {width} x {height}).");

        var data = new float[width * height * 3];
        for (int i = 0; i < data.Length; i++) data[i] = rgb[i] / 255f;
        return new ColorLut(height, data);
    }

    /// <summary>A LUT from the lines of a .cube file (3D tables with the usual 0..1 domain).</summary>
    public static ColorLut ParseCube(IEnumerable<string> lines)
    {
        int size = 0, count = 0, number = 0;
        float[] data = Array.Empty<float>();

        foreach (var raw in lines)
        {
            number++;
            var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0].StartsWith('#')) continue;

            switch (parts[0])
            {
                case "TITLE":
                    continue;
                case "LUT_1D_SIZE":
                    throw new InvalidDataException("1D LUTs are not supported, only 3D ones (LUT_3D_SIZE).");
                case "LUT_3D_SIZE":
                    if (size != 0 || parts.Length != 2 || !int.TryParse(parts[1], out size) || size < MinSize || size > MaxSize)
                        throw new InvalidDataException($"line {number}: LUT_3D_SIZE must appear once and be {MinSize} to {MaxSize}.");
                    data = new float[size * size * size * 3];
                    continue;
                case "DOMAIN_MIN":
                case "DOMAIN_MAX":
                    float expected = parts[0] == "DOMAIN_MIN" ? 0f : 1f;
                    if (parts.Length != 4 || parts.Skip(1).Any(p => Number(p, number) != expected))
                        throw new InvalidDataException($"line {number}: only the 0..1 domain is supported.");
                    continue;
            }

            if (parts[0] == "LUT_3D_INPUT_RANGE")   // Resolve's way of writing the domain
            {
                if (parts.Length != 3)
                    throw new InvalidDataException($"line {number}: LUT_3D_INPUT_RANGE needs two numbers, a min and a max.");
                if (Number(parts[1], number) != 0f || Number(parts[2], number) != 1f)
                    throw new InvalidDataException($"line {number}: LUT_3D_INPUT_RANGE {parts[1]} {parts[2]} is not supported, the input range must be 0 1. Export the LUT again for a 0..1 input.");
                continue;
            }

            if (size == 0) throw new InvalidDataException($"line {number}: LUT_3D_SIZE must come before the values.");
            if (parts.Length != 3) throw new InvalidDataException($"line {number}: expected three numbers.");
            if (count >= size * size * size) throw new InvalidDataException($"line {number}: more values than LUT_3D_SIZE {size} allows.");

            // In a .cube file red changes fastest, then green, then blue
            int r = count % size, g = count / size % size, b = count / (size * size);
            int i = Index(size, r, g, b);
            for (int channel = 0; channel < 3; channel++) data[i + channel] = Number(parts[channel], number);
            count++;
        }

        if (size == 0) throw new InvalidDataException("not a .cube file: there is no LUT_3D_SIZE.");
        if (count != size * size * size) throw new InvalidDataException($"expected {size * size * size} values, found {count}.");
        return new ColorLut(size, data);
    }

    private static float Number(string text, int line) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
            ? value
            : throw new InvalidDataException($"line {line}: '{text}' is not a number.");

    /// <summary>Uploads the strip as the shaders' <c>applyLut</c> reads it: no sRGB decoding, no mipmaps, clamped.</summary>
    internal Texture ToTexture(string name) => Texture.FromLut(Data, Size * Size, Size, name);
}
