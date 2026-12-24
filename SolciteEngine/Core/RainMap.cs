using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// What shelters from the rain: a picture of the depth of the scene seen from straight above, around the camera. A point
/// lower than what the picture holds there has something over it: no drops, no splashes, no wetness (rain_map.glsl).
/// It is drawn again only when the camera nears its edge or something inside it changes (Renderer.Rain.cs), so in a scene
/// that stands still it costs a comparison ten times a second.
/// </summary>
internal sealed class RainMap : IDisposable
{
    /// <summary>Pixels along a side, and the metres they cover: about 6 cm each.</summary>
    public const int Resolution = 1024;
    public const float Width = 64f;

    /// <summary>How far above and below the middle it sees, in metres.</summary>
    public const float Reach = 128f;

    /// <summary>How far the camera goes from the middle before it moves: sideways, and up or down.</summary>
    private const float Slack = 8f, HeightSlack = 32f;

    /// <summary>The unit lit.frag reads it from. A GPU without one (macOS) keeps wet floors under roofs.</summary>
    private const int LitUnit = 20;

    public static bool InLit => GraphicsApi.TextureUnits > LitUnit;

    /// <summary>What the shaders must know, after their version line.</summary>
    internal static string Defines => InLit ? "#define RAIN_MAP_IN_LIT\n" : "";

    private readonly Framebuffer _target = Framebuffer.CreateDepth(Resolution, Resolution);

    /// <summary>World to the map's clip space, as it was last drawn.</summary>
    public Matrix4 Matrix { get; private set; }

    /// <summary>The signature of what it holds; 0 = nothing.</summary>
    public ulong Drawn { get; private set; }

    /// <summary>Where the middle goes for a camera at <paramref name="eye"/>: it stays put until the camera is well off it.</summary>
    internal static Vector3 Recentre(Vector3? middle, Vector3 eye) =>
        middle is { } m && MathF.Abs(eye.X - m.X) <= Slack && MathF.Abs(eye.Z - m.Z) <= Slack && MathF.Abs(eye.Y - m.Y) <= HeightSlack
            ? m : eye;

    /// <summary>The view from above around <paramref name="middle"/>.</summary>
    internal static Matrix4 View(Vector3 middle) =>
        Matrix4.LookAt(middle + new Vector3(0f, Reach, 0f), middle, -Vector3.UnitZ) *
        Matrix4.CreateOrthographic(Width, Width, 0f, 2f * Reach);

    /// <summary>Clears the map and gets it ready to be drawn into.</summary>
    public void Begin(in Matrix4 matrix, ulong signature)
    {
        Matrix = matrix;
        Drawn = signature;
        _target.Bind();
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Less);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.DepthBufferBit);
    }

    public void Forget() => Drawn = 0;

    /// <summary>Points a lit program at the map, or at none. Always: its sampler must have a unit of its own.</summary>
    public static void SetLitUniforms(Shader shader, RainMap? map)
    {
        if (!InLit) return;
        SetUniforms(shader, map, LitUnit);
    }

    public static void SetUniforms(Shader shader, RainMap? map, int unit)
    {
        shader.SetInt("uRainMap", unit);
        shader.SetBool("uRainMapOn", map != null);
        if (map == null) return;
        shader.SetMatrix4("uRainMapMatrix", map.Matrix);
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(TextureTarget.Texture2D, map._target.DepthTexture);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    public void Dispose() => _target.Dispose();
}
