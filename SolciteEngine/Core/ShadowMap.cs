using OpenTK.Graphics.OpenGL4;
using SolciteEngine.Utils;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The sun's cascaded shadow maps: four depth maps around what the camera sees, each covering a longer slice of the view
/// than the one before, so shadows are sharp nearby and still there far away. They share one texture, a tile each
/// (2 x 2). The shaders read it through <c>sun_shadow.glsl</c>.
/// </summary>
public sealed class ShadowMap : IDisposable
{
    public const int Cascades = 4;

    /// <summary>How far behind a cascade (towards the sun) an object still casts its shadow into it, in world units.</summary>
    private const float CasterReach = 200f;

    /// <summary>0 = slices of equal length, 1 = each one a fixed multiple of the previous (more detail up close).</summary>
    private const float SplitLogarithm = 0.85f;

    private static readonly string[] MatrixFields = Fields("uCascadeMatrix");
    private static readonly string[] TexelFields = Fields("uCascadeTexel");
    private static readonly string[] DepthFields = Fields("uCascadeDepth");

    private readonly Framebuffer _framebuffer;
    private readonly Matrix4[] _matrices = new Matrix4[Cascades];
    private readonly float[] _texels = new float[Cascades];
    private readonly float[] _depths = new float[Cascades];
    private float _softness;

    /// <summary>Side of the whole texture; each cascade gets half of it.</summary>
    public int Resolution { get; }

    public int TileSize => Resolution / 2;

    public ShadowMap(int resolution = 4096)
    {
        Resolution = resolution;
        _framebuffer = Framebuffer.CreateDepth(resolution, resolution);
    }

    /// <summary>World to a cascade's clip space (row-vector convention, like every other matrix here).</summary>
    public Matrix4 Matrix(int cascade) => _matrices[cascade];

    /// <summary>Computes the cascades for this view, binds the depth target and clears it.</summary>
    public void Begin(Sun sun, Camera camera)
    {
        Fit(sun.Direction, camera, sun.ShadowDistance, TileSize, _matrices, _texels, _depths);
        _softness = sun.ShadowSoftness;

        _framebuffer.Bind();
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.DepthBufferBit);
    }

    /// <summary>
    /// Where each cascade's slice of the view ends, as a distance from the camera: the first starts at
    /// <see cref="Camera.Near"/>, each next one where the previous ends, the last ends at the shadow distance.
    /// </summary>
    internal static float[] Splits(float cameraNear, float cameraFar, float shadowDistance)
    {
        float near = Math.Max(cameraNear, 0.5f);
        float far = Math.Clamp(shadowDistance, near + 1f, Math.Max(cameraFar, near + 1f));
        var ends = new float[Cascades];
        for (int i = 0; i < Cascades; i++)
        {
            float t = (i + 1f) / Cascades;
            ends[i] = MathHelper.Lerp(near + (far - near) * t, near * MathF.Pow(far / near, t), SplitLogarithm);
        }
        return ends;
    }

    /// <summary>The cascades' matrices, texel sizes and depth ranges for this view (no GPU involved).</summary>
    internal static void Fit(Vector3 direction, Camera camera, float shadowDistance, int tileSize,
        Matrix4[] matrices, float[] texels, float[] depths)
    {
        var up = MathF.Abs(direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        // Rotation into the light's frame only: it never moves, so snapping below is stable.
        var view = Matrix4.LookAt(-direction, Vector3.Zero, up);

        float tan = MathF.Tan(camera.Fov * MathUtil.Deg2Rad * 0.5f);
        float k2 = tan * tan * (1f + camera.AspectRatio * camera.AspectRatio);   // (corner off the axis / distance)^2

        var ends = Splits(camera.Near, camera.Far, shadowDistance);
        float start = camera.Near;
        for (int i = 0; i < Cascades; i++)
        {
            float end = ends[i];

            // The smallest sphere around this slice of the view: its size does not change as the camera turns, so the
            // shadow texels keep their size and the edges do not crawl.
            float along = Math.Min(end, 0.5f * (start + end) * (1f + k2));
            float radius = MathF.Sqrt((end - along) * (end - along) + end * end * k2) * 1.05f;   // margin for filtering
            float texel = 2f * radius / tileSize;

            var center = Vector4.TransformRow(new Vector4(camera.Position + camera.Front * along, 1f), view);
            float x = MathF.Round(center.X / texel) * texel;   // the window moves in whole texels
            float y = MathF.Round(center.Y / texel) * texel;
            float depth = -center.Z;
            var projection = Matrix4.CreateOrthographicOffCenter(x - radius, x + radius, y - radius, y + radius,
                depth - radius - CasterReach, depth + radius);

            matrices[i] = view * projection;
            texels[i] = texel;
            depths[i] = 2f * radius + CasterReach;
            start = end;
        }
    }

    /// <summary>Limits drawing to one cascade's tile.</summary>
    public void SelectCascade(int cascade) =>
        GL.Viewport(cascade % 2 * TileSize, cascade / 2 * TileSize, TileSize, TileSize);

    /// <summary>The uniforms of <c>sun_shadow.glsl</c> (the texture itself is bound by the caller).</summary>
    public void SetUniforms(Shader shader)
    {
        for (int i = 0; i < Cascades; i++)
        {
            shader.SetMatrix4(MatrixFields[i], _matrices[i]);
            shader.SetFloat(TexelFields[i], _texels[i]);
            shader.SetFloat(DepthFields[i], _depths[i]);
        }
        shader.SetFloat("uShadowSoftness", _softness);
    }

    public int DepthTexture => _framebuffer.DepthTexture;

    public void Bind(TextureUnit unit) => _framebuffer.BindDepthTexture(unit);

    public void Dispose() => _framebuffer.Dispose();

    private static string[] Fields(string name) => Enumerable.Range(0, Cascades).Select(i => $"{name}[{i}]").ToArray();
}
