using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Effects;

/// <summary>
/// The bright artefacts a camera lens makes when the sun is in view: a row of ghosts across the screen, a halo ring, a
/// glow and an anamorphic streak. They are tinted by the sun's colour (orange at sunset), vanish when the sun is hidden
/// behind something or leaves the screen, and fade in a storm. Added to the HDR image before the bloom, which softens them.
/// </summary>
public sealed class LensFlareEffect : SinglePassEffect
{
    private Vector2 _sunUv;
    private Vector3 _color;

    protected override string ShaderName => "fx_lensflare";

    public float Intensity { get; set; } = 0.6f;

    /// <summary>Number of ghosts (0 .. 8).</summary>
    public int Ghosts { get; set; } = 5;

    /// <summary>Spacing of the ghosts along the line through the screen centre.</summary>
    public float Dispersal { get; set; } = 0.32f;

    /// <summary>Colour fringing on the ghosts (0 = none).</summary>
    public float Chroma { get; set; } = 0.04f;

    /// <summary>Strength of the ring around the sun.</summary>
    public float Halo { get; set; } = 0.6f;

    /// <summary>Radius of that ring, in screen heights.</summary>
    public float HaloRadius { get; set; } = 0.28f;

    /// <summary>Strength of the horizontal anamorphic streak (0 = off).</summary>
    public float Streak { get; set; } = 0.25f;

    /// <summary>Strength of the glow around the sun.</summary>
    public float Glow { get; set; } = 0.5f;

    public override bool ShouldRun(PostContext context)
    {
        var sun = context.Scene.Sun;
        if (Intensity <= 0f || sun is not { IsEmitting: true }) return false;

        // None once the sun is below the horizon or under an overcast sky
        float t = MathUtil.Clamp((-sun.Direction.Y + 0.02f) / 0.08f, 0f, 1f);
        float fade = t * t * (3f - 2f * t);
        float storm = MathUtil.Clamp(context.Scene.Storm / 0.6f, 0f, 1f);
        fade *= 1f - storm * storm * (3f - 2f * storm);

        // Where the sun is on screen (it is infinitely far away); it must be in front of the camera
        var camera = context.Camera;
        var clip = Vector4.TransformRow(new Vector4(camera.Position - sun.Direction * 1000f, 1f),
            camera.ViewMatrix * camera.UnjitteredProjectionMatrix);
        if (clip.W <= 0.001f) return false;
        var ndc = clip.Xy / clip.W;
        _sunUv = ndc * 0.5f + new Vector2(0.5f);

        // Fades as the sun leaves the screen: the flare needs the sun nearly in view
        float offscreen = MathF.Max(MathF.Abs(ndc.X), MathF.Abs(ndc.Y)) - 1f;
        fade *= MathUtil.Clamp(1f - offscreen / 0.4f, 0f, 1f);
        if (fade <= 0.001f) return false;

        var light = sun.LightColor;
        float max = MathF.Max(light.X, MathF.Max(light.Y, MathF.Max(light.Z, 1e-4f)));
        _color = light / max * (Intensity * fade);
        return true;
    }

    protected override void SetUniforms(Shader shader, PostContext context)
    {
        shader.SetVector2("uSunUV", _sunUv);
        shader.SetVector3("uColor", _color);
        shader.SetInt("uGhosts", Math.Clamp(Ghosts, 0, 8));
        shader.SetFloat("uDispersal", Dispersal);
        shader.SetFloat("uChroma", Chroma);
        shader.SetFloat("uHalo", Halo);
        shader.SetFloat("uHaloRadius", MathF.Max(HaloRadius, 0.01f));
        shader.SetFloat("uStreak", Streak);
        shader.SetFloat("uGlow", Glow);
    }
}
