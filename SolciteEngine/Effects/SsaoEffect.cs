using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Effects;

/// <summary>
/// Screen-space ambient occlusion: darkens creases, corners and the contact between objects and the ground.
/// Built from the depth buffer alone (normals are rebuilt from it): a noisy occlusion pass, a depth-aware blur
/// (horizontal then vertical, so it never bleeds across object edges), then it is multiplied onto the HDR image
/// before fog and bloom.
/// </summary>
public sealed class SsaoEffect : PostEffect
{
    private Shader? _ao, _blur, _apply;
    private Framebuffer? _a, _b;
    private int _width, _height;

    /// <summary>How far, in world units, an object can hide its surroundings.</summary>
    public float Radius { get; set; } = 0.6f;

    /// <summary>Strength of the darkening (0 = none).</summary>
    public float Intensity { get; set; } = 1.2f;

    /// <summary>Contrast: higher values keep open areas clean and darken only the deep creases.</summary>
    public float Power { get; set; } = 1.5f;

    /// <summary>Depth tolerance in world units; raise it if flat surfaces look dirty.</summary>
    public float Bias { get; set; } = 0.03f;

    /// <summary>The effect fades out between these two distances from the camera.</summary>
    public float FadeStart { get; set; } = 40f;
    public float FadeEnd { get; set; } = 90f;

    /// <summary>Blur on or off. On, the grain of the occlusion is smoothed away without softening object edges.</summary>
    public bool Blur { get; set; } = true;

    /// <summary>How strictly the blur stops at depth steps (higher = sharper edges, a little more grain left).</summary>
    public float BlurSharpness { get; set; } = 60f;

    public override void Apply(PostContext context, int input)
    {
        _ao ??= LoadShader(context, "fx_ssao");
        _blur ??= LoadShader(context, "fx_ssao_blur");
        _apply ??= LoadShader(context, "fx_ssao_apply");
        EnsureTargets(context);

        var camera = context.Camera;
        var texel = new Vector2(1f / context.Width, 1f / context.Height);
        GL.Disable(EnableCap.Blend);

        // 1. raw occlusion -> A
        var viewProj = camera.ViewMatrix * camera.ProjectionMatrix;
        _a!.Bind();
        _ao.Use();
        _ao.SetInt("uDepth", 1);
        _ao.SetVector2("uTexel", texel);
        _ao.SetMatrix4("uViewProj", viewProj);
        _ao.SetMatrix4("uInvViewProj", Matrix4.Invert(viewProj));
        _ao.SetVector3("uCameraPos", camera.Position);
        _ao.SetFloat("uNear", camera.Near);
        _ao.SetFloat("uFar", camera.Far);
        _ao.SetFloat("uRadius", MathF.Max(Radius, 0.01f));
        _ao.SetFloat("uIntensity", Intensity);
        _ao.SetFloat("uPower", MathF.Max(Power, 0.01f));
        _ao.SetFloat("uBias", Bias);
        _ao.SetFloat("uFadeStart", FadeStart);
        _ao.SetFloat("uFadeEnd", FadeEnd);
        context.BindTexture(TextureUnit.Texture1, context.DepthTexture);
        context.DrawQuad();

        // 2. depth-aware blur: A -> B (horizontal), B -> A (vertical)
        if (Blur)
        {
            _blur.Use();
            _blur.SetInt("uInput", 0);
            _blur.SetInt("uDepth", 1);
            _blur.SetVector2("uTexel", texel);
            _blur.SetFloat("uNear", camera.Near);
            _blur.SetFloat("uFar", camera.Far);
            _blur.SetFloat("uSharpness", BlurSharpness);

            _b!.Bind();
            _blur.SetVector2("uDirection", new Vector2(1, 0));
            context.BindTexture(TextureUnit.Texture0, _a.ColorTexture);
            context.DrawQuad();

            _a.Bind();
            _blur.SetVector2("uDirection", new Vector2(0, 1));
            context.BindTexture(TextureUnit.Texture0, _b.ColorTexture);
            context.DrawQuad();
        }

        // 3. scene * occlusion -> the chain's output
        context.BindOutput();
        _apply.Use();
        _apply.SetInt("uInput", 0);
        _apply.SetInt("uAo", 2);
        context.BindTexture(TextureUnit.Texture2, _a.ColorTexture);
        context.BindTexture(TextureUnit.Texture0, input);
        context.DrawQuad();
    }

    private void EnsureTargets(PostContext context)
    {
        if (_a != null && _width == context.Width && _height == context.Height) return;
        _a?.Dispose();
        _b?.Dispose();
        _a = Framebuffer.CreateColor(context.Width, context.Height, 0, hdr: true, DepthMode.None);
        _b = Framebuffer.CreateColor(context.Width, context.Height, 0, hdr: true, DepthMode.None);
        _width = context.Width;
        _height = context.Height;
    }

    public override void Dispose()
    {
        _a?.Dispose();
        _b?.Dispose();
        _a = _b = null;
        base.Dispose();
    }
}
