// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// SAAIL's distance field of the scene around the camera: how far every point is from the closest surface. A compute shader
/// (field_merge.comp, OpenGL 4.3) puts it together from the fields of the meshes (<see cref="MeshDistanceField"/>) and the
/// heights of the terrains, one level per grid of probes, and only where something changed or came into reach. Like the
/// global distance field of Lumen (Wright et al., SIGGRAPH 2022). Shaders read it through field.glsl.
/// </summary>
internal sealed class GlobalField : IDisposable
{
    private const int LookInterval = 4;   // frames between two looks at what moved

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBody   // Body in field_merge.comp
    {
        public Vector4 ToLocal0, ToLocal1, ToLocal2, ToWorld0, ToWorld1, ToWorld2, BoxMin, BoxMax, Corner, Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBrick
    {
        public Vector4i At, Place;
    }

    private sealed class Ground
    {
        public required Terrain Terrain;
        public int Texture;
        public float[] Heights = Array.Empty<float>();
        public Vector3 Position;
        public bool Visible;
        public int Seen;
    }

    private readonly FieldBricks _bricks = new();
    private readonly FieldBodies _bodies = new();
    private readonly FieldAtlas _atlas = new();
    private readonly Dictionary<UInt128, Vector3i> _placed = new();   // where each mesh's field is in the atlas
    private readonly List<Ground> _grounds = new();
    private readonly Shader _merge;
    private readonly int[] _levels = new int[SaailGrids.Levels];
    private readonly int _bodyBuffer = GL.GenBuffer(), _brickBuffer = GL.GenBuffer(), _listBuffer = GL.GenBuffer();
    private int _atlasTexture, _frame, _look, _listed;
    private float _spacing;
    private bool _bodiesChanged, _full;

    private readonly List<FieldBricks.Brick> _taken = new();
    private readonly List<GpuBrick> _gpuBricks = new();
    private int[] _brickAt = Array.Empty<int>();
    private int[] _list = Array.Empty<int>();

    public GlobalField(string shaderDirectory) => _merge = Shader.Compute(Path.Combine(shaderDirectory, "field_merge.comp"));

    /// <summary>Bricks still to be merged.</summary>
    public int Pending => _bricks.DirtyCount;

    /// <summary>Those of them that show another place's distances.</summary>
    public int Entering => _bricks.EnteringCount;

    /// <summary>True if the last <see cref="Update"/> found something moved, reshaped or measured.</summary>
    public bool Changed { get; private set; }

    /// <summary>Bricks merged by the last <see cref="Update"/>.</summary>
    public int Merged { get; private set; }

    /// <summary>Forgets everything (another scene).</summary>
    public void Reset()
    {
        _bodies.Clear();
        foreach (var ground in _grounds) GL.DeleteTexture(ground.Texture);
        _grounds.Clear();
        _bricks.Reset(_bricks.Counts);
        _bodiesChanged = true;
        _frame = 0;
    }

    /// <summary>
    /// Brings the field up to date: at most <paramref name="most"/> bricks of it, or all of it and with every mesh, however
    /// long that takes, if <paramref name="fill"/>.
    /// </summary>
    public void Update(SaailGrids grids, Vector3 eye, IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains, MeshFieldStore store, int most, bool fill)
    {
        if (_levels[0] == 0 || _bricks.Counts != grids.Counts)
        {
            CreateLevels(grids.Counts);
            _bricks.Reset(grids.Counts);
        }
        // Another distance between the probes leaves no brick where it was, even if its number is the same
        if (_spacing != grids.Spacing(0))
        {
            _spacing = grids.Spacing(0);
            _bricks.Reset(grids.Counts);
        }
        for (int level = 0; level < SaailGrids.Levels; level++) _bricks.Follow(level, grids.Origin(level));

        Changed = false;
        if (_frame++ % LookInterval == 0 || fill)
        {
            LookAtBodies();
            if (fill && store.Pending > 0)
            {
                store.Wait();
                LookAtBodies();
            }
            LookAtGround(grids, objects, terrains);
        }
        Merged = 0;
        if (_bricks.DirtyCount == 0) return;
        if (_bodiesChanged) SendBodies(store);
        _bricks.Take(eye, grids.Spacing, fill ? int.MaxValue : most, _taken);
        Merged = _taken.Count;
        Merge(grids);

        void LookAtBodies()
        {
            if (!_bodies.Look(objects, terrains, store)) return;
            _bodiesChanged = true;
            foreach (var box in _bodies.Changes) Mark(grids, box);
        }
    }

    private void Mark(SaailGrids grids, Aabb box)
    {
        Changed = true;
        for (int level = 0; level < SaailGrids.Levels; level++)
            _bricks.Mark(box, level, grids.Spacing(level), grids.Origin(level));
    }

    private void CreateLevels(Vector3i counts)
    {
        var size = counts * FieldBricks.Side;
        for (int level = 0; level < _levels.Length; level++)
        {
            if (_levels[level] != 0) GL.DeleteTexture(_levels[level]);
            _levels[level] = Create3D(size, SizedInternalFormat.R16f, TextureWrapMode.Repeat);
        }
    }

    private static int Create3D(Vector3i size, SizedInternalFormat format, TextureWrapMode wrap)
    {
        int texture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture3D, texture);
        GL.TexStorage3D(TextureTarget3d.Texture3D, 1, format, size.X, size.Y, size.Z);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapS, (int)wrap);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapT, (int)wrap);
        GL.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapR, (int)wrap);
        GL.BindTexture(TextureTarget.Texture3D, 0);
        return texture;
    }

    // ---- terrains --------------------------------------------------------------------------------

    /// <summary>Takes in the terrains' heights. Only what was sculpted since the last look is merged again.</summary>
    private void LookAtGround(SaailGrids grids, IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains)
    {
        _look++;
        foreach (var terrain in terrains)
        {
            var ground = _grounds.Find(g => g.Terrain == terrain);
            if (ground == null) _grounds.Add(ground = new Ground { Terrain = terrain });
            ground.Seen = _look;
            bool visible = terrain.Object.Visible && objects.Contains(terrain.Object);
            var position = terrain.Object.Position;
            var heights = terrain.Heights;
            bool whole = ground.Heights.Length == 0 || visible != ground.Visible || position != ground.Position;
            if (!whole && (!visible || heights.SequenceEqual(ground.Heights))) continue;

            if (whole && ground.Heights.Length > 0 && ground.Visible) MarkGround(grids, ground, 0, 0, terrain.Resolution, terrain.Resolution);
            int row = terrain.Resolution + 1;
            int x0 = row, z0 = row, x1 = -1, z1 = -1;
            if (whole) (x0, z0, x1, z1) = (0, 0, row - 1, row - 1);
            else
                for (int i = 0; i < heights.Length; i++)
                {
                    if (heights[i] == ground.Heights[i]) continue;
                    (x0, x1) = (Math.Min(x0, i % row), Math.Max(x1, i % row));
                    (z0, z1) = (Math.Min(z0, i / row), Math.Max(z1, i / row));
                }
            if (!whole) MarkGround(grids, ground, x0, z0, x1, z1);   // where it was
            ground.Heights = heights.ToArray();
            ground.Position = position;
            ground.Visible = visible;
            if (visible) MarkGround(grids, ground, x0, z0, x1, z1);  // and where it is now
            SendHeights(ground, row);
        }
        for (int i = _grounds.Count - 1; i >= 0; i--)
        {
            var ground = _grounds[i];
            if (ground.Seen == _look) continue;
            if (ground.Visible) MarkGround(grids, ground, 0, 0, ground.Terrain.Resolution, ground.Terrain.Resolution);
            GL.DeleteTexture(ground.Texture);
            _grounds.RemoveAt(i);
        }
    }

    private void MarkGround(SaailGrids grids, Ground ground, int x0, int z0, int x1, int z1)
    {
        var terrain = ground.Terrain;
        int row = terrain.Resolution + 1;
        float low = float.MaxValue, high = float.MinValue;
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                low = MathF.Min(low, ground.Heights[z * row + x]);
                high = MathF.Max(high, ground.Heights[z * row + x]);
            }
        if (low > high) return;
        // Solid all the way down, but deep in the ground the distance is the same wherever the surface is
        bool everything = x1 - x0 == row - 1 && z1 - z0 == row - 1;
        var corner = ground.Position - new Vector3(terrain.Width * 0.5f, 0f, terrain.Depth * 0.5f);
        var cell = new Vector3(terrain.CellWidth, 0f, terrain.CellDepth);
        Mark(grids, new Aabb(corner + new Vector3(x0 - 1, 0f, z0 - 1) * cell + new Vector3(0f, everything ? -1e6f : low, 0f),
                             corner + new Vector3(x1 + 1, 0f, z1 + 1) * cell + new Vector3(0f, high, 0f)));
    }

    private static void SendHeights(Ground ground, int row)
    {
        if (ground.Texture == 0)
        {
            ground.Texture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, ground.Texture);
            GL.TexStorage2D(TextureTarget2d.Texture2D, 1, SizedInternalFormat.R32f, row, row);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        }
        GL.BindTexture(TextureTarget.Texture2D, ground.Texture);
        GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, row, row, PixelFormat.Red, PixelType.Float, ground.Heights);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    // ---- meshes ----------------------------------------------------------------------------------

    private void SendBodies(MeshFieldStore store)
    {
        _bodiesChanged = false;
        PlaceFields(store);

        var bodies = _bodies.Bodies;
        var data = new GpuBody[Math.Max(bodies.Count, 1)];
        for (int i = 0; i < bodies.Count; i++)
        {
            var (key, field, world, _) = bodies[i];
            if (!_placed.TryGetValue(key, out var corner)) continue;   // the atlas is full: Merge leaves it out
            var local = Matrix4.Invert(world);
            float smallest = MathF.Min(world.Row0.Xyz.Length, MathF.Min(world.Row1.Xyz.Length, world.Row2.Xyz.Length));
            data[i] = new GpuBody
            {
                ToLocal0 = local.Column0, ToLocal1 = local.Column1, ToLocal2 = local.Column2,
                ToWorld0 = new Vector4(world.Column0.Xyz, field.Range), ToWorld1 = new Vector4(world.Column1.Xyz, smallest), ToWorld2 = world.Column2,
                BoxMin = new Vector4(field.Box.Min), BoxMax = new Vector4(field.Box.Max),
                Corner = new Vector4((Vector3)corner), Size = new Vector4((Vector3)field.Size),
            };
        }
        Send(_bodyBuffer, data, data.Length);
    }

    /// <summary>Gives every mesh's field a place in the atlas. When it is full, those no longer used go, then it grows.</summary>
    private void PlaceFields(MeshFieldStore store)
    {
        if (TryPlace(all: _full) || _full) return;

        var used = new HashSet<UInt128>();
        foreach (var body in _bodies.Bodies) used.Add(body.Key);
        store.KeepOnly(used);
        _placed.Clear();
        _atlas.Clear();
        while (!TryPlace())
        {
            _placed.Clear();
            if (_atlas.Grow())
            {
                if (_atlasTexture != 0) GL.DeleteTexture(_atlasTexture);
                _atlasTexture = Create3D(_atlas.Size, (SizedInternalFormat)All.R16Snorm, TextureWrapMode.ClampToEdge);
                continue;
            }
            // As large as it gets: whatever fits
            _atlas.Clear();
            TryPlace(all: true);
            if (!_full) Log.Warn("SAAIL: too many different meshes for the distance field; some are left out of it.");
            _full = true;
            break;
        }

        bool TryPlace(bool all = false)
        {
            bool everything = true;
            foreach (var body in _bodies.Bodies)
            {
                if (_placed.ContainsKey(body.Key)) continue;
                if (_atlas.Take(body.Field.Size) is { } corner)
                {
                    _placed[body.Key] = corner;
                    Upload(body.Field, corner);
                }
                else if (all) everything = false;
                else return false;
            }
            return everything;
        }
    }

    private void Upload(MeshDistanceField field, Vector3i corner)
    {
        GL.BindTexture(TextureTarget.Texture3D, _atlasTexture);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 2);
        GL.TexSubImage3D(TextureTarget.Texture3D, 0, corner.X, corner.Y, corner.Z, field.Size.X, field.Size.Y, field.Size.Z,
            PixelFormat.Red, PixelType.Short, field.Data);
        GL.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        GL.BindTexture(TextureTarget.Texture3D, 0);
    }

    // ---- merging ---------------------------------------------------------------------------------

    private void Merge(SaailGrids grids)
    {
        _merge.Use();
        _merge.SetInt("uAtlas", 0);
        _merge.SetInt("uHeights", 1);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindTexture(TextureTarget.Texture3D, _atlasTexture);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, _bodyBuffer);
        for (int level = 0; level < SaailGrids.Levels; level++)
        {
            float spacing = grids.Spacing(level);
            if (!ListBodies(level, spacing)) continue;
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _brickBuffer);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, _listBuffer);
            GL.BindImageTexture(0, _levels[level], 0, true, 0, TextureAccess.ReadWrite, SizedInternalFormat.R16f);
            _merge.SetFloat("uSpacing", spacing);
            _merge.SetBool("uTerrain", false);
            GL.DispatchCompute(_gpuBricks.Count, 1, 1);

            GL.ActiveTexture(TextureUnit.Texture1);
            foreach (var ground in _grounds)
            {
                if (!ground.Visible) continue;
                GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit);
                GL.BindTexture(TextureTarget.Texture2D, ground.Texture);
                _merge.SetBool("uTerrain", true);
                _merge.SetVector3("uTerrainOrigin", ground.Position);
                _merge.SetVector2("uTerrainSize", new Vector2(ground.Terrain.Width, ground.Terrain.Depth));
                _merge.SetFloat("uTerrainCells", ground.Terrain.Resolution);
                GL.DispatchCompute(_gpuBricks.Count, 1, 1);
            }
            GL.BindTexture(TextureTarget.Texture2D, 0);
            GL.ActiveTexture(TextureUnit.Texture0);
        }
        GL.MemoryBarrier(MemoryBarrierFlags.TextureFetchBarrierBit | MemoryBarrierFlags.ShaderImageAccessBarrierBit);
        GL.BindImageTexture(0, 0, 0, true, 0, TextureAccess.ReadWrite, SizedInternalFormat.R16f);
        GL.BindTexture(TextureTarget.Texture3D, 0);
        for (int i = 0; i < 3; i++) GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, i, 0);
    }

    /// <summary>Lists the bodies in reach of each brick taken from a level. False if there are no such bricks.</summary>
    private bool ListBodies(int level, float spacing)
    {
        _gpuBricks.Clear();
        var (low, high) = (new Vector3i(int.MaxValue), new Vector3i(int.MinValue));   // the box of these bricks
        foreach (var brick in _taken)
        {
            if (brick.Level != level) continue;
            low = Vector3i.ComponentMin(low, brick.At);
            high = Vector3i.ComponentMax(high, brick.At);
            _gpuBricks.Add(new GpuBrick { At = new Vector4i(brick.At, 0), Place = new Vector4i(_bricks.Wrapped(brick.At), 0) });
        }
        if (_gpuBricks.Count == 0) return false;

        var box = high - low + Vector3i.One;
        int total = box.X * box.Y * box.Z;
        if (_brickAt.Length < total) _brickAt = new int[total];
        Array.Fill(_brickAt, -1, 0, total);
        for (int i = 0; i < _gpuBricks.Count; i++) _brickAt[IndexOf(_gpuBricks[i].At.Xyz)] = i;

        // Once to count, once to fill in
        var bricks = CollectionsMarshal.AsSpan(_gpuBricks);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int b = 0; b < _bodies.Bodies.Count; b++)
            {
                var body = _bodies.Bodies[b];
                var size = body.Bounds.Size;
                if (MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < spacing / FieldBricks.Side) continue;   // lost between the points
                if (!_placed.ContainsKey(body.Key)) continue;
                var (first, last) = FieldBricks.Reached(body.Bounds, spacing, low, box);
                for (int z = first.Z; z <= last.Z; z++)
                    for (int y = first.Y; y <= last.Y; y++)
                        for (int x = first.X; x <= last.X; x++)
                        {
                            int at = _brickAt[IndexOf(new Vector3i(x, y, z))];
                            if (at < 0) continue;
                            ref var brick = ref bricks[at];
                            if (pass == 1) _list[brick.At.W + brick.Place.W] = b;
                            brick.Place.W++;
                        }
            }
            if (pass == 1) break;
            int length = 0;
            foreach (ref var brick in bricks)
            {
                brick.At.W = length;
                length += brick.Place.W;
                brick.Place.W = 0;
            }
            if (_list.Length < length) _list = new int[length * 3 / 2];
            _listed = length;
        }
        Send(_brickBuffer, bricks.ToArray(), bricks.Length);
        Send(_listBuffer, _list.Length == 0 ? new int[1] : _list, Math.Max(_listed, 1));
        return true;

        int IndexOf(Vector3i at) => at.X - low.X + box.X * (at.Y - low.Y + box.Y * (at.Z - low.Z));
    }

    private static void Send<T>(int buffer, T[] data, int count) where T : unmanaged
    {
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, count * Marshal.SizeOf<T>(), data, BufferUsageHint.StreamDraw);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    /// <summary>What field.glsl reads: three textures from <paramref name="firstUnit"/> on.</summary>
    public void SetUniforms(Shader shader, SaailGrids grids, int firstUnit)
    {
        shader.SetVector3("uFieldCounts", grids.Counts);
        for (int level = 0; level < SaailGrids.Levels; level++)
        {
            float spacing = grids.Spacing(level);
            var min = ((Vector3)grids.Origin(level) - new Vector3(0.5f)) * spacing;
            shader.SetInt($"uField{level}", firstUnit + level);
            shader.SetFloat($"uFieldSpacing[{level}]", spacing);
            shader.SetVector3($"uFieldMin[{level}]", min);
            shader.SetVector3($"uFieldMax[{level}]", min + (Vector3)grids.Counts * spacing);
            GL.ActiveTexture(TextureUnit.Texture0 + firstUnit + level);
            GL.BindTexture(TextureTarget.Texture3D, _levels[level]);
        }
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    public void Dispose()
    {
        _merge.Dispose();
        foreach (int texture in _levels) GL.DeleteTexture(texture);
        GL.DeleteTexture(_atlasTexture);
        foreach (var ground in _grounds) GL.DeleteTexture(ground.Texture);
        GL.DeleteBuffer(_bodyBuffer);
        GL.DeleteBuffer(_brickBuffer);
        GL.DeleteBuffer(_listBuffer);
    }
}
