using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Effects;

/// <summary>
/// Screen-space contact shadows: a short ray is marched from every pixel towards the sun through the depth buffer.
/// Where the sun reaches a surface, it adds the small, sharp shadows the shadow map is too coarse for (under a rock, a stem, a hand on a wall) and
/// anchors objects on the ground. It runs on the HDR image, before fog and bloom, and fades out with distance and
/// when the sun goes down.
/// </summary>
public sealed class ContactShadowsEffect : PostEffect
{
    private Shader? _shader;
    private float _sunFade;

    /// <summary>How long, in world units, the ray towards the sun is (it grows a little with distance).</summary>
    public float Length { get; set; } = 0.6f;

    /// <summary>Blockers deeper than this (world units, along the view) let the light through behind them: avoids dark halos.</summary>
    public float Thickness { get; set; } = 0.5f;

    /// <summary>Darkness of the shadow (0 = none, 1 = black). The sky light stays, so keep it below 1.</summary>
    public float Intensity { get; set; } = 0.6f;

    /// <summary>Quality: ray steps per pixel.</summary>
    public int Steps { get; set; } = 16;

    /// <summary>The effect fades out between these two distances from the camera.</summary>
    public float FadeStart { get; set; } = 30f;
    public float FadeEnd { get; set; } = 70f;

    public override bool ShouldRun(PostContext context)
    {
        var sun = context.Scene.Sun;
        if (sun is not { IsEmitting: true }) return false;

        // No sun, no contact shadow: fade as it sets, and under an overcast sky.
        float t = MathUtil.Clamp((-sun.Direction.Y + 0.02f) / 0.08f, 0f, 1f);
        _sunFade = t * t * (3f - 2f * t);
        float storm = MathUtil.Clamp(context.Scene.Storm / 0.6f, 0f, 1f);
        _sunFade *= 1f - storm * storm * (3f - 2f * storm);
        return _sunFade > 0.001f && Intensity > 0f;
    }

    public override void Apply(PostContext context, int input)
    {
        _shader ??= LoadShader(context, "fx_contactshadow");
        var camera = context.Camera;
        var sun = context.Scene.Sun!;
        var viewProj = camera.ViewMatrix * camera.ProjectionMatrix;

        GL.Disable(EnableCap.Blend);
        context.BindOutput();
        _shader.Use();
        _shader.SetInt("uInput", 0);
        _shader.SetInt("uDepth", 1);
        _shader.SetVector2("uTexel", new Vector2(1f / context.Width, 1f / context.Height));
        _shader.SetMatrix4("uViewProj", viewProj);
        _shader.SetMatrix4("uInvViewProj", Matrix4.Invert(viewProj));
        _shader.SetVector3("uCameraPos", camera.Position);
        _shader.SetVector3("uSunDir", sun.DirectionToSun);
        _shader.SetFloat("uNear", camera.Near);
        _shader.SetFloat("uFar", camera.Far);
        _shader.SetFloat("uLength", MathF.Max(Length, 0.01f));
        _shader.SetFloat("uThickness", MathF.Max(Thickness, 0.01f));
        _shader.SetFloat("uIntensity", MathUtil.Clamp(Intensity, 0f, 1f));
        _shader.SetFloat("uFadeStart", FadeStart);
        _shader.SetFloat("uFadeEnd", FadeEnd);
        _shader.SetFloat("uSunFade", _sunFade);
        _shader.SetInt("uSteps", Math.Clamp(Steps, 2, 64));
        bool shadows = context.ShadowTexture != 0;
        _shader.SetBool("uShadowsEnabled", shadows);
        if (shadows)
        {
            _shader.SetInt("uShadowMap", 2);
            _shader.SetFloat("uShadowBias", sun.ShadowBias);
            context.SunShadow!.SetUniforms(_shader);
            context.BindTexture(TextureUnit.Texture2, context.ShadowTexture);
        }
        context.BindTexture(TextureUnit.Texture1, context.DepthTexture);
        context.BindTexture(TextureUnit.Texture0, input);
        context.DrawQuad();
    }
}
