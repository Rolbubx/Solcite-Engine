using SolciteEngine.Core;

namespace SolciteEngine.Effects;

/// <summary>
/// Fast approximate anti-aliasing: smooths jagged edges that MSAA does not reach (shader edges, grass, alpha cutouts).
/// Runs on the display-ready colour, before sharpening, vignette and grain.
/// </summary>
public sealed class FxaaEffect : SinglePassEffect
{
    protected override string ShaderName => "fx_fxaa";
    public override PostStage Stage => PostStage.Ldr;

    /// <summary>How much thin lines and isolated bright pixels are softened (0 = edges only, 1 = a lot).</summary>
    public float Subpixel { get; set; } = 0.75f;

    /// <summary>Minimum relative contrast for a pixel to count as an edge (lower = smoother but softer).</summary>
    public float EdgeThreshold { get; set; } = 0.125f;

    /// <summary>Contrast below this is ignored, so dark areas stay clean.</summary>
    public float EdgeThresholdMin { get; set; } = 0.0312f;

    protected override void SetUniforms(Shader shader, PostContext context)
    {
        shader.SetFloat("uSubpixel", Subpixel);
        shader.SetFloat("uEdgeThreshold", EdgeThreshold);
        shader.SetFloat("uEdgeThresholdMin", EdgeThresholdMin);
    }
}
