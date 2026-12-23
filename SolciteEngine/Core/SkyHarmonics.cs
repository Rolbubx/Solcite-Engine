namespace SolciteEngine.Core;

/// <summary>Real spherical harmonics up to order 2 (the same formulas as <c>shBasis</c> in lit.frag).</summary>
internal static class SkyHarmonics
{
    public static void Basis(OpenTK.Mathematics.Vector3 d, Span<float> y)
    {
        y[0] = 0.282095f;
        y[1] = 0.488603f * d.Y;
        y[2] = 0.488603f * d.Z;
        y[3] = 0.488603f * d.X;
        y[4] = 1.092548f * d.X * d.Y;
        y[5] = 1.092548f * d.Y * d.Z;
        y[6] = 0.315392f * (3f * d.Z * d.Z - 1f);
        y[7] = 1.092548f * d.X * d.Z;
        y[8] = 0.546274f * (d.X * d.X - d.Y * d.Y);
    }
}
