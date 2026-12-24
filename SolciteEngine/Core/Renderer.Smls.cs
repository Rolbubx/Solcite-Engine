// Proprietary (SMLS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// SMLS, the Solcite Multiple Light System: shadows for many spot and point lights in one atlas. A light close to the camera
/// gets a large tile and a far one a small tile, and a tile is drawn again only when what it shows changes.
/// </summary>
public sealed partial class Renderer
{
    private readonly SmlsCache _smls = new();
    private Framebuffer? _smlsAtlas;
    private readonly Dictionary<Light, LightTree.LightShadow> _lightShadows = new();
    private readonly List<SmlsCache.Caster> _smlsCasters = new();
    private readonly List<GameObject> _smlsInside = new();

    /// <summary>Spot and point lights that have a shadow map this frame.</summary>
    public int ShadowedLights => _lightShadows.Count;

    /// <summary>Shadow maps of those lights drawn again this frame (a point light has six); the others were kept.</summary>
    public int ShadowMapsDrawn { get; private set; }

    private void RenderLightShadows(Scene scene, Camera camera)
    {
        _lightShadows.Clear();
        ShadowMapsDrawn = 0;
        if (!ShadowsEnabled) return;

        float pixelsPerUnit = _outputHeight / (2f * MathF.Tan(camera.Fov * MathHelper.Pi / 360f));
        _smls.Plan(scene, camera.Position, pixelsPerUnit);
        if (_smls.Entries.Count == 0) return;

        int size = _smls.AtlasSize;
        _smlsAtlas ??= Framebuffer.CreateDepth(size, size);
        _smlsAtlas.Resize(size, size);   // the cache forgot every tile when the size changed
        SmlsCache.Collect(_visible, _smlsCasters);

        foreach (var entry in _smls.Entries)
        {
            var tile = entry.Tiles[0];
            float side = (float)tile.Size / size;
            if (entry.Light is SpotLight spot)
            {
                var matrix = SmlsAtlas.SpotMatrix(spot, out float tanHalf);
                DrawShadowTile(entry, 0, matrix);
                _lightShadows[spot] = new LightTree.LightShadow(side, Corner(tile), tanHalf, matrix);
                continue;
            }

            var point = (PointLight)entry.Light;
            var corners = new Vector2[6];
            for (int face = 0; face < 6; face++)
            {
                corners[face] = Corner(entry.Tiles[face]);
                DrawShadowTile(entry, face, SmlsAtlas.PointMatrix(point, face, tile.Size));
            }
            _lightShadows[point] = new LightTree.LightShadow(side, default, 0f, default, corners);
        }

        if (ShadowMapsDrawn > 0)
        {
            GL.Disable(EnableCap.PolygonOffsetFill);
            GL.Disable(EnableCap.ScissorTest);
        }

        Vector2 Corner(SmlsTile t) => new Vector2(t.X, t.Y) / size;
    }

    private void DrawShadowTile(SmlsCache.Entry entry, int face, in Matrix4 matrix)
    {
        var tile = entry.Tiles[face];
        ulong signature = SmlsCache.Signature(matrix, tile, _smlsCasters, _smlsInside);
        if (entry.Drawn[face] == signature) return;
        entry.Drawn[face] = signature;

        if (ShadowMapsDrawn++ == 0)
        {
            _smlsAtlas!.Bind();
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.ScissorTest);
            GL.Enable(EnableCap.PolygonOffsetFill);   // slope-scaled bias against shadow acne
            GL.PolygonOffset(2f, 4f);
            SetPolygonMode(false);
            Depth.Use();
        }
        GL.Viewport(tile.X, tile.Y, tile.Size, tile.Size);
        GL.Scissor(tile.X, tile.Y, tile.Size, tile.Size);   // the clear must leave the other tiles alone
        GL.Clear(ClearBufferMask.DepthBufferBit);
        Depth.SetMatrix4("uLightSpace", matrix);
        ClusterCuller.Current?.SetPass(matrix);
        foreach (var obj in _smlsInside)
            if (!Instancing || !_batcher.AddDepth(obj, culling: false)) obj.DrawShadow(Depth);
        _batcher.DrawDepth(Depth, culling: false);   // this tile's batches, before the next tile is selected
    }
}
