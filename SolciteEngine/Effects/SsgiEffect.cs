using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Effects;

/// <summary>
/// Screen-space global illumination: light bounces from what is on screen onto its surroundings, so a sunlit red wall
/// tints the floor next to it and a bright floor lights the underside of the objects above it. Rays leave every pixel
/// over its hemisphere and are marched through the depth buffer; where one hits, the lit colour found there is the
/// bounced light. A noisy gather pass, a depth-aware colour blur, then the result is added to the HDR image. Like SSAO
/// it is built from the depth buffer alone (normals are rebuilt from it); it only knows what is visible, so off-screen
/// objects bounce nothing (the sky light and reflection probes still cover the rest). Run it before the SSAO, which then
/// darkens creases in the added light too, and before the TAA, which averages its noise over frames.
/// </summary>
public sealed class SsgiEffect : PostEffect
{
    private Shader? _gather, _blur, _apply;
    private Framebuffer? _a, _b;
    private int _width, _height;
    private int _frame;

    /// <summary>How far, in world units, light can bounce.</summary>
    public float Radius { get; set; } = 5f;

    /// <summary>Strength of the bounced light (0 = none).</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>
    /// Share of the bounced light added where SAAIL or an irradiance volume already lights the surfaces with bounces
    /// (0 = none there, 1 = as outside). What is left restores the fine detail between probes; none is needed, or added,
    /// with <see cref="SaailSettings.Detail"/>.
    /// </summary>
    public float InVolume { get; set; } = 0.35f;

    /// <summary>Blockers deeper than this (world units, along the view) are passed behind: avoids light from thin things.</summary>
    public float Thickness { get; set; } = 1f;

    /// <summary>How much the receiving surface's own colour tints the bounce (0 = white light, 1 = fully tinted).</summary>
    public float ColorBleed { get; set; } = 0.7f;

    /// <summary>Quality: rays per pixel (more = less noise, slower).</summary>
    public int Rays { get; set; } = 4;

    /// <summary>Quality: steps per ray.</summary>
    public int Steps { get; set; } = 8;

    /// <summary>Brightest value a bounced sample may carry; lower it if sun glints leave sparkles.</summary>
    public float MaxBrightness { get; set; } = 6f;

    /// <summary>The effect fades out between these two distances from the camera.</summary>
    public float FadeStart { get; set; } = 40f;
    public float FadeEnd { get; set; } = 90f;

    /// <summary>How strictly the blur stops at depth steps (higher = sharper edges, a little more grain left).</summary>
    public float BlurSharpness { get; set; } = 40f;

    // With SAAIL's detail there is nothing left to add where it reaches
    public override bool ShouldRun(PostContext context) => Intensity > 0f &&
        !(context is { HasProbeDetail: true, ProbeBox.Half: var half } && MathF.Min(half.X, MathF.Min(half.Y, half.Z)) >= FadeEnd);

    public override void Apply(PostContext context, int input)
    {
        _gather ??= LoadShader(context, "fx_ssgi");
        _blur ??= LoadShader(context, "fx_ssgi_blur");
        _apply ??= LoadShader(context, "fx_ssgi_apply");
        EnsureTargets(context);

        var camera = context.Camera;
        var texel = new Vector2(1f / context.Width, 1f / context.Height);
        var viewProj = camera.ViewMatrix * camera.ProjectionMatrix;
        // Lower quality levels (1..3) trade rays for speed
        int rays = Math.Clamp(Rays - Math.Max(context.Quality - 1, 0), 1, 16);
        GL.Disable(EnableCap.Blend);

        // 1. noisy bounced light -> A
        _a!.Bind();
        _gather.Use();
        _gather.SetInt("uInput", 0);
        _gather.SetInt("uDepth", 1);
        _gather.SetVector2("uTexel", texel);
        _gather.SetMatrix4("uViewProj", viewProj);
        _gather.SetMatrix4("uInvViewProj", Matrix4.Invert(viewProj));
        _gather.SetVector3("uCameraPos", camera.Position);
        _gather.SetFloat("uNear", camera.Near);
        _gather.SetFloat("uFar", camera.Far);
        _gather.SetFloat("uRadius", MathF.Max(Radius, 0.1f));
        _gather.SetFloat("uThickness", MathF.Max(Thickness, 0.05f));
        _gather.SetFloat("uMaxBrightness", MathF.Max(MaxBrightness, 0.1f));
        _gather.SetFloat("uFadeStart", FadeStart);
        _gather.SetFloat("uFadeEnd", FadeEnd);
        _gather.SetFloat("uFrame", _frame++ & 63);
        _gather.SetInt("uRays", rays);
        _gather.SetInt("uSteps", Math.Clamp(Steps, 2, 32));
        context.BindTexture(TextureUnit.Texture1, context.DepthTexture);
        context.BindTexture(TextureUnit.Texture0, input);
        context.DrawQuad();

        // 2. depth-aware blur: A -> B (horizontal), B -> A (vertical)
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

        // 3. scene + bounced light -> the chain's output
        context.BindOutput();
        _apply.Use();
        _apply.SetInt("uInput", 0);
        _apply.SetInt("uGi", 2);
        _apply.SetInt("uDepth", 1);
        _apply.SetBool("uVolume", context.ProbeBox != null);
        if (context.ProbeBox is { } box)
        {
            _apply.SetMatrix4("uInvViewProj", Matrix4.Invert(viewProj));
            _apply.SetVector3("uGiCenter", box.Center);
            _apply.SetVector3("uGiHalf", box.Half);
            _apply.SetVector3("uGiFade", box.Fade);
            _apply.SetFloat("uInVolume", context.HasProbeDetail ? 0f : Math.Clamp(InVolume, 0f, 1f));
        }
        context.BindTexture(TextureUnit.Texture1, context.DepthTexture);
        _apply.SetFloat("uIntensity", MathF.Max(Intensity, 0f));
        _apply.SetFloat("uColorBleed", Math.Clamp(ColorBleed, 0f, 1f));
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
