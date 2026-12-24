using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Effects;

/// <summary>
/// Temporal anti-aliasing. Every frame the camera is shifted by a fraction of a pixel (a Halton pattern), and the result
/// is blended with the previous frames, reprojected with the camera's motion. Each pixel is thus averaged over several
/// sample positions: it smooths edges, shader aliasing, thin grass and shimmering, which MSAA cannot reach.
/// When the scene is drawn smaller than the picture (<see cref="Core.DynamicResolution"/>), it also scales it up: the
/// history is kept at full size, and each pixel of it takes the most from the frames whose samples land close to it.
/// Runs on the HDR image, before depth of field and bloom. Moving objects are not tracked (there is no velocity buffer):
/// the history is clamped to the colours around the pixel, which limits ghosting. Turn FXAA off while this is on.
/// </summary>
public sealed class TaaEffect : PostEffect
{
    private const int PatternLength = 8;
    private Vector2 _jitter;   // of this frame, in pixels of what the scene is drawn into

    private Shader? _resolve, _copy;
    private readonly Framebuffer?[] _history = new Framebuffer?[2];
    private int _write;
    private int _width, _height;
    private int _frame;
    private bool _valid;
    private double _lastTime = double.NegativeInfinity;
    private Matrix4 _prevViewProj;

    /// <summary>Weight of the new frame: low = smoother but slower to catch up (0.05 .. 0.3).</summary>
    public float Blend { get; set; } = 0.1f;

    /// <summary>How tightly the history is held to the colours around the pixel: low = less ghosting, more shimmer (0.5 .. 2).</summary>
    public float Clip { get; set; } = 1.25f;

    /// <summary>Size of the sub-pixel shift (1 = a full pixel of jitter; lower gives a sharper, less anti-aliased image).</summary>
    public float JitterScale { get; set; } = 1f;

    internal override bool Upscales => true;

    /// <summary>The next sub-pixel offset, in pixels (called by the renderer before it draws the scene).</summary>
    /// <param name="scale">Size of the drawn scene relative to the picture: the smaller, the longer the pattern.</param>
    public Vector2 NextJitter(float scale = 1f)
    {
        // Scaled up, a pixel of the picture needs more positions before a sample has been near it
        int length = (int)MathF.Ceiling(PatternLength / Math.Clamp(scale * scale, 0.0625f, 1f) - 0.01f);
        _frame = (_frame + 1) % length;
        return _jitter = new Vector2(Halton(_frame + 1, 2) - 0.5f, Halton(_frame + 1, 3) - 0.5f) * JitterScale;
    }

    private static float Halton(int index, int radix)
    {
        float result = 0f, f = 1f;
        while (index > 0)
        {
            f /= radix;
            result += f * (index % radix);
            index /= radix;
        }
        return result;
    }

    public override void Apply(PostContext context, int input)
    {
        _resolve ??= LoadShader(context, "fx_taa");
        _copy ??= LoadShader(context, "fx_copy");

        // The history is stale after a resize, or when the effect was off for a moment
        if (_history[0] == null || _width != context.Width || _height != context.Height)
        {
            _history[0]?.Dispose();
            _history[1]?.Dispose();
            _history[0] = Framebuffer.CreateColor(context.Width, context.Height, 0, hdr: true, DepthMode.None);
            _history[1] = Framebuffer.CreateColor(context.Width, context.Height, 0, hdr: true, DepthMode.None);
            _width = context.Width;
            _height = context.Height;
            _valid = false;
        }
        if (context.Time - _lastTime > 0.5) _valid = false;
        _lastTime = context.Time;

        var camera = context.Camera;
        var view = camera.ViewMatrix;
        var viewProj = view * camera.UnjitteredProjectionMatrix;
        if (!_valid) _prevViewProj = viewProj;

        int read = 1 - _write;
        GL.Disable(EnableCap.Blend);
        _history[_write]!.Bind();
        _resolve.Use();
        _resolve.SetInt("uInput", 0);
        _resolve.SetInt("uDepth", 1);
        _resolve.SetInt("uHistory", 2);
        _resolve.SetVector2("uTexel", new Vector2(1f / context.Width, 1f / context.Height));
        _resolve.SetBool("uUpscale", context.RenderWidth != context.Width || context.RenderHeight != context.Height);
        _resolve.SetVector2("uInputSize", new Vector2(context.RenderWidth, context.RenderHeight));
        _resolve.SetVector2("uJitter", _jitter);
        _resolve.SetMatrix4("uInvViewProj", Matrix4.Invert(view * camera.ProjectionMatrix));
        _resolve.SetMatrix4("uViewProj", viewProj);
        _resolve.SetMatrix4("uPrevViewProj", _prevViewProj);
        _resolve.SetFloat("uBlend", Math.Clamp(Blend, 0.02f, 1f));
        _resolve.SetFloat("uClip", MathF.Max(Clip, 0.1f));
        _resolve.SetBool("uValid", _valid);
        context.BindTexture(TextureUnit.Texture2, _history[read]!.ColorTexture);
        context.BindTexture(TextureUnit.Texture1, context.DepthTexture);
        context.BindTexture(TextureUnit.Texture0, input);
        context.DrawQuad();

        // The result goes on to the rest of the chain
        context.BindOutput();
        _copy.Use();
        _copy.SetInt("uInput", 0);
        context.BindTexture(TextureUnit.Texture0, _history[_write]!.ColorTexture);
        context.DrawQuad();

        _prevViewProj = viewProj;
        _write = read;
        _valid = true;
    }

    public override void Dispose()
    {
        _history[0]?.Dispose();
        _history[1]?.Dispose();
        _history[0] = _history[1] = null;
        base.Dispose();
    }
}
