using SolciteEngine.Core;

namespace SolciteEngine.Tests;

public class ColorLutTests
{
    // Size 2, "swap red and blue", in .cube order (red changes fastest)
    private static readonly string[] Swap =
    {
        "# comment", "TITLE \"swap\"", "DOMAIN_MIN 0 0 0", "DOMAIN_MAX 1.0 1.0 1.0", "LUT_3D_SIZE 2", "",
        "0 0 0", "0 0 1", "0 1 0", "0 1 1", "1 0 0", "1 0 1", "1 1 0", "1 1 1",
    };

    [Fact]
    public void CubeValuesLandOnTheirGridPoints()
    {
        var lut = ColorLut.ParseCube(Swap);

        Assert.Equal(2, lut.Size);
        Assert.Equal((0f, 0f, 1f), lut[1, 0, 0]);
        Assert.Equal((0f, 1f, 0f), lut[0, 1, 0]);
        Assert.Equal((1f, 0f, 0f), lut[0, 0, 1]);
    }

    [Fact]
    public void UnitInputRangeIsAccepted() =>
        Assert.Equal(2, ColorLut.ParseCube(Swap.Prepend("LUT_3D_INPUT_RANGE 0.000000 1.000000")).Size);

    [Theory]
    [InlineData("LUT_3D_INPUT_RANGE 0 2")]
    [InlineData("LUT_3D_INPUT_RANGE -0.1 1")]
    [InlineData("LUT_3D_INPUT_RANGE 0")]
    public void OtherInputRangesAreRefusedByName(string line)
    {
        var error = Assert.Throws<InvalidDataException>(() => ColorLut.ParseCube(Swap.Prepend(line)));
        Assert.Contains("LUT_3D_INPUT_RANGE", error.Message);
    }

    [Theory]
    [InlineData("LUT_1D_SIZE 2")]
    [InlineData("0 0 0")]
    [InlineData("LUT_3D_SIZE 500")]
    [InlineData("DOMAIN_MAX 2 2 2")]
    [InlineData("LUT_3D_SIZE 2")]   // no values
    public void BadCubeFilesAreRefused(string line) =>
        Assert.Throws<InvalidDataException>(() => ColorLut.ParseCube(new[] { line }));

    [Fact]
    public void IdentityStripReadsAsIdentity()
    {
        var rgb = new byte[4 * 2 * 3];
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 4; x++)
        {
            int i = (y * 4 + x) * 3;
            (rgb[i], rgb[i + 1], rgb[i + 2]) = ((byte)(x % 2 * 255), (byte)(y * 255), (byte)(x / 2 * 255));
        }

        Assert.Equal(ColorLut.Identity().Data, ColorLut.FromStrip(rgb, 4, 2).Data);
        Assert.Throws<InvalidDataException>(() => ColorLut.FromStrip(rgb, 3, 2));
    }

    [Theory]
    [InlineData("TealOrange")]
    [InlineData("Vintage")]
    [InlineData("Noir")]
    public void BundledLutsLoad(string name) =>
        Assert.Equal(17, ColorLut.Load(Path.Combine(AppContext.BaseDirectory, "Shaders", "LUTs", name + ".cube")).Size);
}
