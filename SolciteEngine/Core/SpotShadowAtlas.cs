using SolciteEngine.Utils;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// One depth texture holding the shadow maps of up to 16 spot lights, a tile each, so the lit shader needs a
/// single extra texture. It has room for 4 (2 x 2) until more are wanted, then for 16 (4 x 4). Each spot is rendered with a perspective projection that just covers its cone.
/// </summary>
public sealed class SpotShadowAtlas : IDisposable
{
    public const int TileSize = 1024;
    /// <summary>The most spot lights that can cast shadows at once.</summary>
    public const int MaxSpots = 16;

    /// <summary>Tiles per side.</summary>
    public int Tiles { get; private set; } = 2;

    private readonly Framebuffer _framebuffer = Framebuffer.CreateDepth(TileSize * 2, TileSize * 2);

    public int DepthTexture => _framebuffer.DepthTexture;

    /// <summary>Near plane of every spot shadow map (the shader linearises depth with it).</summary>
    public const float Near = 0.1f;

    /// <summary>Binds the atlas, with room for <paramref name="spots"/> tiles, and clears it (once per frame, before the tiles are drawn).</summary>
    public void Begin(int spots)
    {
        if (spots > Tiles * Tiles)
        {
            Tiles = 4;
            _framebuffer.Resize(TileSize * Tiles, TileSize * Tiles);
        }
        _framebuffer.Bind();
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.Clear(ClearBufferMask.DepthBufferBit);
    }

    /// <summary>Limits drawing to one tile.</summary>
    public void SelectTile(int tile) =>
        GL.Viewport(tile % Tiles * TileSize, tile / Tiles * TileSize, TileSize, TileSize);

    /// <summary>The corner of a tile in the texture, 0..1.</summary>
    public Vector2 Corner(int tile) => new Vector2(tile % Tiles, tile / Tiles) / Tiles;

    /// <summary>World to the spot's clip space, and the tangent of half its field of view.</summary>
    public static Matrix4 LightMatrix(SpotLight spot, out float tanHalfFov)
    {
        float halfFov = Math.Clamp(spot.OuterAngle * 1.08f, 5f, 85f) * MathUtil.Deg2Rad;   // a little wider than the cone: the soft edge is filtered
        tanHalfFov = MathF.Tan(halfFov);
        var up = MathF.Abs(spot.Direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4.LookAt(spot.Position, spot.Position + spot.Direction, up);
        var projection = Matrix4.CreatePerspectiveFieldOfView(halfFov * 2f, 1f, Near, MathF.Max(spot.Range, Near + 1f));
        return view * projection;
    }

    public void Bind(TextureUnit unit) => _framebuffer.BindDepthTexture(unit);

    public void Dispose() => _framebuffer.Dispose();
}
