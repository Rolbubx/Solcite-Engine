using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Effects;

/// <summary>
/// Screen-space reflections: smooth and metallic surfaces (floors, polished props, wet ground) reflect the objects
/// on screen that have <see cref="GameObject.CastReflection"/> ticked. A ray is marched through the depth buffer along the mirrored view direction; where it hits
/// something, that pixel's colour is blended in. Where it finds nothing (sky, off screen) the reflection the lit shader
/// already drew (sky light or reflection probe) stays. How reflective a surface is comes from its Metallic and
/// Roughness: the lit shader leaves it in the alpha of the HDR image, so this effect has to run first in the chain
/// (before anything that rewrites the image, such as the ambient occlusion).
/// </summary>
public sealed class SsrEffect : PostEffect
{
    private Shader? _shader;

    /// <summary>How far, in world units, a reflected ray can travel.</summary>
    public float MaxDistance { get; set; } = 40f;

    /// <summary>Blockers deeper than this (world units, along the view) are passed behind: avoids smeared reflections of thin things.</summary>
    public float Thickness { get; set; } = 0.6f;

    /// <summary>Strength of the effect (0 = none).</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>Quality: ray steps per pixel.</summary>
    public int Steps { get; set; } = 32;

    /// <summary>The effect fades out between these two distances from the camera.</summary>
    public float FadeStart { get; set; } = 40f;
    public float FadeEnd { get; set; } = 100f;

    public override bool ShouldRun(PostContext context) => Intensity > 0f && context.ReflectionCasterTexture != 0;

    public override void Apply(PostContext context, int input)
    {
        _shader ??= LoadShader(context, "fx_ssr");
        var camera = context.Camera;
        var viewProj = camera.ViewMatrix * camera.ProjectionMatrix;

        GL.Disable(EnableCap.Blend);
        context.BindOutput();
        _shader.Use();
        _shader.SetInt("uInput", 0);
        _shader.SetInt("uDepth", 1);
        _shader.SetInt("uCasters", 2);
        _shader.SetVector2("uTexel", new Vector2(1f / context.Width, 1f / context.Height));
        _shader.SetMatrix4("uViewProj", viewProj);
        _shader.SetMatrix4("uInvViewProj", Matrix4.Invert(viewProj));
        _shader.SetVector3("uCameraPos", camera.Position);
        _shader.SetFloat("uNear", camera.Near);
        _shader.SetFloat("uFar", camera.Far);
        _shader.SetFloat("uMaxDistance", MathF.Max(MaxDistance, 0.1f));
        _shader.SetFloat("uThickness", MathF.Max(Thickness, 0.01f));
        _shader.SetFloat("uIntensity", MathUtil.Clamp(Intensity, 0f, 1f));
        _shader.SetFloat("uFadeStart", FadeStart);
        _shader.SetFloat("uFadeEnd", FadeEnd);
        _shader.SetInt("uSteps", Math.Clamp(Steps, 4, 96));
        context.BindTexture(TextureUnit.Texture2, context.ReflectionCasterTexture);
        context.BindTexture(TextureUnit.Texture1, context.DepthTexture);
        context.BindTexture(TextureUnit.Texture0, input);
        context.DrawQuad();
    }
}
