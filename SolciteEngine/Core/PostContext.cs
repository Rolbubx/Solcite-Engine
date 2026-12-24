using OpenTK.Graphics.OpenGL4;

namespace SolciteEngine.Core;

/// <summary>Per-frame information and helpers handed to every <see cref="PostEffect"/>.</summary>
public sealed class PostContext
{
    private readonly string _shaderDirectory;
    private readonly Mesh _quad;

    internal PostContext(string shaderDirectory, Mesh quad)
    {
        _shaderDirectory = shaderDirectory;
        _quad = quad;
    }

    /// <summary>
    /// Size in pixels of what this effect draws into: with <see cref="DynamicResolution"/>, that of the scene up to
    /// temporal anti-aliasing, that of the picture from there on.
    /// </summary>
    public int Width { get; internal set; }
    public int Height { get; internal set; }

    /// <summary>Size the scene and its depth were drawn at.</summary>
    public int RenderWidth { get; internal set; }
    public int RenderHeight { get; internal set; }

    /// <summary>Resolved scene depth (non-linear, 1.0 where nothing was drawn, e.g. the sky).</summary>
    public int DepthTexture { get; internal set; }

    /// <summary>Renderer quality level, 0 (best) to 3 (fastest): effects with a cost knob should lower it.</summary>
    public int Quality { get; internal set; }

    /// <summary>The sun's shadow cascades (depth texture); 0 when shadows are off.</summary>
    public int ShadowTexture { get; internal set; }

    /// <summary>Depth of the objects that cast reflections (1.0 elsewhere); 0 when none is in view.</summary>
    public int ReflectionCasterTexture { get; internal set; }
    /// <summary>The cascades' matrices and sizes, for shaders that include <c>sun_shadow.glsl</c>.</summary>
    public ShadowMap? SunShadow { get; internal set; }

    /// <summary>The box where irradiance probes (SAAIL or a volume) light this frame, or null.</summary>
    internal ProbeBox? ProbeBox { get; set; }

    /// <summary>SAAIL already lights what is close together there (<see cref="SaailDetail"/>).</summary>
    internal bool HasProbeDetail { get; set; }

    public Camera Camera { get; internal set; } = null!;
    public Scene Scene { get; internal set; } = null!;

    /// <summary>Seconds since the renderer started, and since the previous frame.</summary>
    public float Time { get; internal set; }
    public float DeltaTime { get; internal set; }

    /// <summary>Lower-left corner, in window pixels, of the area of the window's framebuffer the result is drawn into.</summary>
    internal OpenTK.Mathematics.Vector2i OutputOffset { get; set; }

    /// <summary>Where this effect's result must end up; null means <see cref="FinalTarget"/>, or the window's framebuffer.</summary>
    internal Framebuffer? Output { get; set; }

    /// <summary>An offscreen target the finished image is drawn into instead of the window (offline rendering); null = the window.</summary>
    internal Framebuffer? FinalTarget { get; set; }

    /// <summary>Binds the chain's output target (use after rendering into internal buffers).</summary>
    public void BindOutput()
    {
        if (Output != null) Output.Bind();
        else if (FinalTarget != null) FinalTarget.Bind();
        else Framebuffer.BindDefault(OutputOffset.X, OutputOffset.Y, Width, Height);
    }

    /// <summary>Compiles the shared fullscreen vertex shader with Shaders/&lt;name&gt;.frag.</summary>
    public Shader LoadShader(string fragmentName) =>
        new(Path.Combine(_shaderDirectory, "post.vert"), Path.Combine(_shaderDirectory, fragmentName + ".frag"));

    public void BindTexture(TextureUnit unit, int texture)
    {
        GL.ActiveTexture(unit);
        GL.BindTexture(TextureTarget.Texture2D, texture);
    }

    public void DrawQuad() => _quad.Draw();
}
