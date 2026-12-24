using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core.Fluid;

/// <summary>
/// Draws <see cref="FluidVolume"/>s. The arrays of the simulation go to the graphics card as they are, only the part that
/// changed, and fluid.vert makes the surface from them. The CPU just picks the blocks of 16 x 16 squares to draw: those
/// with water in or next to them, in view.
/// </summary>
internal sealed class FluidRenderer : IDisposable
{
    // Units that the frame's own uniforms (shadows, probes, puddles) leave free
    private const int SceneColor = 0, SceneDepth = 1, Ripples = 2, Floors = 4, Ceilings = 6, Depths = 8, FlowsX = 9, FlowsZ = 14;
    private const int Block = FluidTile.Size;

    /// <summary>What the graphics card has of a volume.</summary>
    private sealed class Copy : IDisposable
    {
        public readonly int[] Textures = new int[5];   // floors, ceilings, depths, flows along x and z
        public FluidSolver? Solver;                     // whose arrays they are: another one when the volume was resized
        public int Layers;
        public int BlocksX, BlocksZ;
        public bool[][] Ledges = Array.Empty<bool[]>();   // per layer, per block: some ground steps down in it

        public void Dispose()
        {
            if (Layers > 0) GL.DeleteTextures(Textures.Length, Textures);
            Layers = 0;
        }
    }

    private readonly Dictionary<FluidVolume, Copy> _copies = new();
    private readonly List<Vector3i> _blocks = new(), _ledges = new();
    private readonly List<(int x0, int z0, int x1, int z1)> _areas = new();
    private readonly int _vao, _instances;
    private bool _disposed;

    public FluidRenderer(string shaderDirectory)
    {
        Shader = new Shader(Path.Combine(shaderDirectory, "fluid.vert"), Path.Combine(shaderDirectory, "fluid.frag"));
        _vao = GL.GenVertexArray();
        _instances = GL.GenBuffer();
        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instances);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribIPointer(0, 3, VertexAttribIntegerType.Int, Marshal.SizeOf<Vector3i>(), IntPtr.Zero);
        GL.VertexAttribDivisor(0, 1);
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
    }

    public Shader Shader { get; }

    /// <summary>Forgets the volumes that are no longer in the scene.</summary>
    public void Keep(IReadOnlyList<FluidVolume> volumes)
    {
        foreach (var volume in _copies.Keys.Where(v => !volumes.Contains(v)).ToArray())
        {
            _copies[volume].Dispose();
            _copies.Remove(volume);
        }
    }

    /// <summary>True if any of it can be seen: there is water, in view.</summary>
    public static bool Visible(FluidVolume volume, Frustum? frustum)
    {
        if (!volume.Enabled) return false;
        if (frustum is { } f && !f.Intersects(Box(volume, 0, 0, volume.CellsX + 1, volume.CellsZ + 1))) return false;
        foreach (var tiles in volume.Solver.Tiles)
            foreach (var tile in tiles)
                if (tile.Deepest > FluidSolver.Film * 0.5f) return true;
        return false;
    }

    // How high the water stands is only known column by column: tall enough for any
    private static Aabb Box(FluidVolume volume, int x, int z, int width, int depth)
    {
        var min = volume.Corner + new Vector3((x - 1) * volume.CellSize, 0f, (z - 1) * volume.CellSize);
        return new Aabb(min, min + new Vector3((width + 1) * volume.CellSize, 2000f, (depth + 1) * volume.CellSize));
    }

    /// <summary>
    /// Draws a volume over the scene. The shader already has the uniforms of the frame. Returns the number of draw calls.
    /// </summary>
    public int Draw(FluidVolume volume, Framebuffer scene, Texture ripples, float time, Camera camera, Frustum? frustum)
    {
        var copy = Update(volume);
        Shader.Use();
        Shader.SetInt("uSceneColor", SceneColor);
        Shader.SetInt("uSceneDepth", SceneDepth);
        Shader.SetInt("uRippleMap", Ripples);
        scene.BindColorTexture(TextureUnit.Texture0 + SceneColor);
        scene.BindDepthTexture(TextureUnit.Texture0 + SceneDepth);
        ripples.Bind(TextureUnit.Texture0 + Ripples);
        Bind(copy, 0, Floors, "uFloor");
        Bind(copy, 1, Ceilings, "uCeiling");
        Bind(copy, 2, Depths, "uDepth");
        Bind(copy, 3, FlowsX, "uFlowX");
        Bind(copy, 4, FlowsZ, "uFlowZ");
        GL.ActiveTexture(TextureUnit.Texture0);

        Shader.SetVector2i("uTexels", new Vector2i(volume.CellsX + 2, volume.CellsZ + 2));
        Shader.SetVector3("uCorner", volume.Corner);
        Shader.SetFloat("uCell", volume.CellSize);
        Shader.SetFloat("uTime", time);
        Shader.SetFloat("uNear", camera.Near);
        Shader.SetFloat("uFar", camera.Far);
        Shader.SetVector3("uShallowColor", MathUtil.ToLinear(volume.ShallowColor));
        Shader.SetVector3("uDeepColor", MathUtil.ToLinear(volume.DeepColor));
        Shader.SetVector3("uAbsorption", volume.Absorption);
        Shader.SetFloat("uDepthColorRate", volume.DepthColorRate);
        Shader.SetFloat("uRippleStrength", volume.RippleStrength);
        Shader.SetFloat("uRefractionStrength", volume.RefractionStrength);
        Shader.SetFloat("uFoamAmount", volume.FoamAmount);
        Shader.SetFloat("uCaustics", volume.Caustics);
        Shader.SetFloat("uSparkle", volume.Sparkle);

        int calls = 0;
        GL.BindVertexArray(_vao);
        for (int layer = 0; layer < copy.Layers; layer++)
        {
            PickBlocks(volume, copy, layer, frustum);
            Shader.SetInt("uLayer", layer);
            calls += DrawBlocks(_blocks, 6, ledges: false);
            calls += DrawBlocks(_ledges, 48, ledges: true);
        }
        GL.BindVertexArray(0);
        return calls;
    }

    private int DrawBlocks(List<Vector3i> blocks, int each, bool ledges)
    {
        if (blocks.Count == 0) return 0;
        Shader.SetBool("uLedges", ledges);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instances);
        GL.BufferData(BufferTarget.ArrayBuffer, blocks.Count * Marshal.SizeOf<Vector3i>(),
            ref MemoryMarshal.GetReference(CollectionsMarshal.AsSpan(blocks)), BufferUsageHint.StreamDraw);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        GL.DrawArraysInstanced(PrimitiveType.Triangles, 0, Block * Block * each, blocks.Count);
        return 1;
    }

    private void Bind(Copy copy, int texture, int unit, string name)
    {
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(TextureTarget.Texture2DArray, copy.Textures[texture]);
        Shader.SetInt(name, unit);
    }

    // ---- what to draw ------------------------------------------------------------------------------------
    // Texel 0 is the solid border of the arrays, so block b has the columns 16 b - 1 to 16 b + 15: those of tile b, and
    // the last ones of the tile before.

    private void PickBlocks(FluidVolume volume, Copy copy, int layer, Frustum? frustum)
    {
        _blocks.Clear();
        _ledges.Clear();
        var solver = volume.Solver;
        var tiles = solver.Tiles[layer];
        bool Water(int x, int z) => x >= 0 && z >= 0 && x < solver.TilesX && z < solver.TilesZ &&
                                    tiles[z * solver.TilesX + x].Deepest > FluidSolver.Film * 0.5f;
        for (int z = 0; z < copy.BlocksZ; z++)
        for (int x = 0; x < copy.BlocksX; x++)
        {
            if (!Water(x, z) && !Water(x - 1, z) && !Water(x, z - 1) && !Water(x - 1, z - 1)) continue;
            if (frustum is { } f && !f.Intersects(Box(volume, x * Block, z * Block, Block, Block))) continue;
            var block = new Vector3i(x, z, copy.Ledges[layer][z * copy.BlocksX + x] ? 1 : 0);
            _blocks.Add(block);
            if (block.Z > 0) _ledges.Add(block);
        }
    }

    /// <summary>Some column of the block has its ground more than 1.5 columns' width above that of the next one
    /// (steep slopes count too: the shader tells them from ledges).</summary>
    internal static bool HasLedge(FluidVolume volume, int layer, int blockX, int blockZ)
    {
        var solver = volume.Solver;
        int x1 = Math.Min(blockX * Block + Block, volume.CellsX + 1), z1 = Math.Min(blockZ * Block + Block, volume.CellsZ + 1);
        for (int z = blockZ * Block; z <= z1; z++)
        for (int x = blockX * Block; x <= x1; x++)
        {
            float ground = Ground(solver, layer, z * solver.Stride + x);
            if (ground >= FluidSolver.Solid) continue;
            if (x < x1 && Steps(ground, Ground(solver, layer, z * solver.Stride + x + 1))) return true;
            if (z < z1 && Steps(ground, Ground(solver, layer, (z + 1) * solver.Stride + x))) return true;
        }
        return false;

        bool Steps(float a, float b) => b < FluidSolver.Solid && MathF.Abs(a - b) > 1.5f * volume.CellSize;
    }

    /// <summary>The floor of a cell. Without a space in this layer: what one sees looking down from it (as in fluid.vert).</summary>
    private static float Ground(FluidSolver solver, int layer, int cell)
    {
        float floor = solver.Layers[layer].Floor[cell];
        for (int i = layer - 1; i >= 0 && floor >= FluidSolver.Solid; i--)
        {
            floor = solver.Layers[i].Floor[cell];
            if (floor < FluidSolver.Solid && solver.Layers[i].Ceiling[cell] < FluidSolver.Solid) return FluidSolver.Solid;
        }
        return floor;
    }

    // ---- to the graphics card ------------------------------------------------------------------------------

    private Copy Update(FluidVolume volume)
    {
        var solver = volume.Solver;
        if (!_copies.TryGetValue(volume, out var copy)) _copies[volume] = copy = new Copy();
        bool all = copy.Layers != solver.Layers.Count || copy.Solver != solver;
        if (all) Create(copy, volume);

        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        GL.PixelStore(PixelStoreParameter.UnpackRowLength, solver.Stride);
        bool shaped = false;
        for (int i = 0; i < copy.Layers; i++)
        {
            var layer = solver.Layers[i];
            Changed(solver, i, all, spaces: true, _areas);
            foreach (var area in _areas)
            {
                Upload(copy.Textures[0], i, layer.Floor, solver.Stride, area, volume);
                Upload(copy.Textures[1], i, layer.Ceiling, solver.Stride, area, volume);
                shaped = true;
            }
            Changed(solver, i, all, spaces: false, _areas);
            foreach (var area in _areas)
            {
                Upload(copy.Textures[2], i, layer.Depth, solver.Stride, area, volume);
                Upload(copy.Textures[3], i, layer.FlowX, solver.Stride, area, volume);
                Upload(copy.Textures[4], i, layer.FlowZ, solver.Stride, area, volume);
            }
        }
        GL.PixelStore(PixelStoreParameter.UnpackRowLength, 0);

        if (shaped) FindLedges(volume, copy, all);
        foreach (var tiles in solver.Tiles)
            foreach (var tile in tiles) tile.WaterChanged = tile.SpacesChanged = false;
        return copy;
    }

    private static void Create(Copy copy, FluidVolume volume)
    {
        copy.Dispose();
        copy.Solver = volume.Solver;
        copy.Layers = volume.Solver.Layers.Count;
        copy.BlocksX = volume.CellsX / Block + 1;
        copy.BlocksZ = volume.CellsZ / Block + 1;
        copy.Ledges = Enumerable.Range(0, copy.Layers).Select(_ => new bool[copy.BlocksX * copy.BlocksZ]).ToArray();
        GL.GenTextures(copy.Textures.Length, copy.Textures);
        GL.ActiveTexture(TextureUnit.Texture0);
        foreach (int texture in copy.Textures)
        {
            GL.BindTexture(TextureTarget.Texture2DArray, texture);
            GL.TexImage3D(TextureTarget.Texture2DArray, 0, PixelInternalFormat.R32f, volume.CellsX + 2, volume.CellsZ + 2, copy.Layers, 0,
                PixelFormat.Red, PixelType.Float, IntPtr.Zero);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            GL.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMaxLevel, 0);
        }
    }

    /// <summary>
    /// Rectangles of texels that hold every tile of a layer that changed: one per row of tiles, or one for several rows
    /// that changed over the same width.
    /// </summary>
    internal static void Changed(FluidSolver solver, int layer, bool all, bool spaces, List<(int x0, int z0, int x1, int z1)> areas)
    {
        areas.Clear();
        if (all)
        {
            areas.Add((0, 0, int.MaxValue, int.MaxValue));
            return;
        }
        var tiles = solver.Tiles[layer];
        for (int z = 0; z < solver.TilesZ; z++)
        {
            int first = -1, last = -1;
            for (int x = 0; x < solver.TilesX; x++)
            {
                var tile = tiles[z * solver.TilesX + x];
                if (!(spaces ? tile.SpacesChanged : tile.WaterChanged)) continue;
                if (first < 0) first = x;
                last = x;
            }
            if (first < 0) continue;
            var row = (x0: first * Block + 1, z0: z * Block + 1, x1: (last + 1) * Block + 1, z1: (z + 1) * Block + 1);
            if (areas.Count > 0 && areas[^1] is var above && above.z1 == row.z0 && above.x0 == row.x0 && above.x1 == row.x1)
                areas[^1] = (row.x0, above.z0, row.x1, row.z1);
            else areas.Add(row);
        }
    }

    private static void Upload(int texture, int layer, float[] values, int stride, (int x0, int z0, int x1, int z1) area, FluidVolume volume)
    {
        int x1 = Math.Min(area.x1, volume.CellsX + 2), z1 = Math.Min(area.z1, volume.CellsZ + 2);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture2DArray, texture);
        GL.TexSubImage3D(TextureTarget.Texture2DArray, 0, area.x0, area.z0, layer, x1 - area.x0, z1 - area.z0, 1,
            PixelFormat.Red, PixelType.Float, ref values[area.z0 * stride + area.x0]);
    }

    private static void FindLedges(FluidVolume volume, Copy copy, bool all)
    {
        var solver = volume.Solver;
        bool Shaped(int x, int z)
        {
            if (x < 0 || z < 0 || x >= solver.TilesX || z >= solver.TilesZ) return false;
            foreach (var tiles in solver.Tiles) if (tiles[z * solver.TilesX + x].SpacesChanged) return true;
            return false;
        }
        for (int z = 0; z < copy.BlocksZ; z++)
        for (int x = 0; x < copy.BlocksX; x++)
        {
            if (!all && !Shaped(x, z) && !Shaped(x - 1, z) && !Shaped(x, z - 1) && !Shaped(x - 1, z - 1)) continue;
            for (int layer = 0; layer < copy.Layers; layer++) copy.Ledges[layer][z * copy.BlocksX + x] = HasLedge(volume, layer, x, z);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var copy in _copies.Values) copy.Dispose();
        _copies.Clear();
        GL.DeleteVertexArray(_vao);
        GL.DeleteBuffer(_instances);
        Shader.Dispose();
    }
}
