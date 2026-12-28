using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>GPU mesh (VAO/VBO/EBO). A CPU copy of the data is kept for picking.</summary>
public sealed class Mesh : IDisposable
{
    private int _vao, _vbo, _ebo;
    private bool _disposed;

    /// <summary>
    /// True when there is no graphics context (unit tests, tools): meshes keep their CPU data (collision, physics) and skip
    /// the GPU upload. Set it before creating any mesh.
    /// </summary>
    public static bool Headless { get; set; }

    public Vertex[] Vertices { get; }
    public uint[] Indices { get; }
    public PrimitiveType PrimitiveType { get; }
    public Aabb Bounds { get; private set; }

    /// <summary>Bone influences of every vertex (null for a mesh that is not skinned). See <see cref="SetSkin"/>.</summary>
    public MeshSkin? Skin { get; private set; }

    /// <summary>The shapes the mesh can take (a smile, a closed eye). See <see cref="SetShapes"/>.</summary>
    internal BlendShape[] Shapes { get; private set; } = Array.Empty<BlendShape>();

    /// <summary>For each vertex the levels of detail add after the mesh's own, the one it was made from.</summary>
    internal int[] ExtraSources => _lods.SelectMany(l => l.ExtraSources).ToArray();

    private int _skinVbo;

    /// <summary>Counts the calls to <see cref="UpdateVertices"/>: what was drawn of an earlier shape is out of date.</summary>
    internal int Revision { get; private set; }
    private UInt128? _geometryKey;

    private MeshLod[] _lods = Array.Empty<MeshLod>();

    /// <summary>Simplified versions, finest first (empty until <see cref="GenerateLods"/>). Level 0 is the mesh itself.</summary>
    public IReadOnlyList<MeshLod> Lods => _lods;

    /// <summary>The cluster hierarchy of a big static mesh (null for any other). See <see cref="ClusterLod"/>.</summary>
    internal ClusterLod? Clusters { get; private set; }

    /// <summary>What the levels of detail are kept under on disk (null when they are not), for Save to ship them.</summary>
    internal UInt128? LevelsKey { get; private set; }

    /// <summary>Its groups of clusters in the streaming pool, which stand in for the full buffers; null when it does not stream.</summary>
    internal StreamedMesh? Streamed { get; private set; }

    /// <summary>The pool cannot hold this mesh: do not try again.</summary>
    internal bool CannotStream { get; set; }

    // The full mesh with every level is only sent to the GPU when something draws from it
    private bool _full, _fullUsed;
    private int _idle;
    private const int IdleFrames = 120;

    // While streaming: the coarsest levels, with only the vertices they use
    private int _coarseVao, _coarseVbo, _coarseEbo, _firstCoarse;
    private long[] _coarseFirst = Array.Empty<long>();

    private int _clusterBuffer;   // the clusters for ClusterCuller, made when first drawn
    private long _clusterStart;   // where the clusters' indices begin in the index buffer

    /// <summary>How much the skeleton enlarges a skinned mesh: its vertices may be in other units than the model.</summary>
    internal float LodScale { get; set; } = 1f;

    /// <summary>
    /// Builds simplified versions of a triangle mesh, drawn in its place when it is small on screen (see
    /// <see cref="Renderer.LevelOfDetail"/>). Imported models do this by themselves.
    /// </summary>
    /// <param name="lockBorder">Keep open edges as they are (for a mesh that touches others edge to edge).</param>
    public void GenerateLods(bool lockBorder = false)
    {
        if (PrimitiveType != PrimitiveType.Triangles) return;
        SetLevels(LoadOrBuildLevels(lockBorder, MeshLodCache.Folder));
    }

    /// <summary>
    /// The levels of detail and clusters of this mesh: read from disk when they were built before (<see cref="MeshLodCache"/>),
    /// else built and kept there. Touches neither the mesh nor the graphics context, so any thread may run it.
    /// </summary>
    /// <param name="cache">The user's cache folder; null = none (the game's own assets are still looked in).</param>
    internal MeshLevels LoadOrBuildLevels(bool lockBorder, string? cache)
    {
        // An edited mesh has a shape of its own, no use tomorrow
        UInt128? key = !Edited && Indices.Length / 3 >= MeshLodCache.MinTriangles && Indices.Length % 3 == 0
            ? MeshLodCache.KeyOf(this, lockBorder, WantsClusters)
            : null;
        if (key is { } known && MeshLodCache.Find(this, known, cache) is { } kept) return kept;

        var lods = MeshSimplifier.Build(Vertices, Indices, lockBorder);
        var clusters = BuildClusters(lods, lockBorder);
        // Without meshoptimizer nothing was built: that must not be remembered
        var levels = new MeshLevels(lods, clusters, MeshSimplifier.Available ? key : null);
        if (levels.Key != null) MeshLodCache.Keep(levels, Vertices.Length, cache);
        return levels;
    }

    private bool WantsClusters => Skin == null && Shapes.Length == 0 && Indices.Length / 3 >= MeshSimplifier.MinClusteredTriangles;

    /// <summary>Clusters for a big mesh that is solid (not foliage) and not skinned.</summary>
    private ClusterLod? BuildClusters(MeshLod[] lods, bool lockBorder)
    {
        if (!WantsClusters || !MeshSimplifier.Available || lods is [{ ExtraVertices.Length: > 0 }, ..]) return null;
        var clusters = ClusterLod.Build(Vertices, Indices, lockBorder);
        // A mesh with no whole level (hard edges everywhere) gets clusters only if they do make it much simpler
        if (lods.Length == 0 && clusters != null &&
            clusters.Clusters.Where(c => float.IsPositiveInfinity(c.ParentError)).Sum(c => c.Count) > Indices.Length / 2)
            return null;
        return clusters;
    }

    internal void SetLevels(MeshLevels levels)
    {
        StopStreaming();
        CannotStream = false;
        _lods = levels.Lods;
        Clusters = levels.Clusters;
        LevelsKey = levels.Key;
        DropClusterBuffer();
        _clusterStart = Indices.Length + _lods.Sum(l => (long)l.Indices.Length);
        _full = false;   // sent when first drawn
    }

    /// <summary>Makes sure the buffers hold the whole mesh and its levels.</summary>
    private void NeedFull()
    {
        _fullUsed = true;
        if (_full) return;
        _full = true;
        GL.GetInteger(GetPName.ArrayBufferBinding, out int bound);   // the copies' attributes, when they are drawn together
        UploadLods();
        GL.BindBuffer(BufferTarget.ArrayBuffer, bound);
    }

    /// <summary>From now on the clusters come from the pool: the full buffers go, but for the coarsest levels.</summary>
    internal void StartStreaming(StreamedMesh streamed)
    {
        Streamed = streamed;
        _firstCoarse = 1;
        while (_firstCoarse <= _lods.Length && _lods[_firstCoarse - 1].Indices.Length > Math.Max(Indices.Length / 16, 3 * 8192)) _firstCoarse++;

        var places = new Dictionary<uint, uint>();
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        _coarseFirst = new long[_lods.Length + 1];
        for (int level = _firstCoarse; level <= _lods.Length; level++)
        {
            _coarseFirst[level] = indices.Count;
            foreach (uint i in _lods[level - 1].Indices)
            {
                if (!places.TryGetValue(i, out uint place))
                {
                    places.Add(i, place = (uint)vertices.Count);
                    vertices.Add(Vertices[i]);   // a mesh with clusters has no levels with vertices of their own
                }
                indices.Add(place);
            }
        }
        if (indices.Count > 0) (_coarseVao, _coarseVbo, _coarseEbo) = Upload(vertices.ToArray(), indices.ToArray());
        if (!_fullUsed) DropFull();
    }

    internal void StopStreaming()
    {
        if (Streamed == null) return;
        Streamed.Dispose();
        Streamed = null;
        if (_coarseVao == 0) return;
        GL.DeleteVertexArray(_coarseVao);
        GL.DeleteBuffer(_coarseVbo);
        GL.DeleteBuffer(_coarseEbo);
        _coarseVao = 0;
    }

    /// <summary>While streaming, once a frame: gives back the full buffers when nothing has drawn from them for a while.</summary>
    internal void TrimFullBuffers()
    {
        _idle = _fullUsed ? 0 : _idle + 1;
        _fullUsed = false;
        if (_idle > IdleFrames) DropFull();
    }

    private void DropFull()
    {
        if (!_full) return;
        _full = false;
        GL.BindVertexArray(0);
        foreach (int buffer in new[] { _vbo, _ebo })
        {
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, buffer);
            GL.BufferData(BufferTarget.CopyWriteBuffer, 0, IntPtr.Zero, BufferUsageHint.StaticDraw);
        }
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        DropClusterBuffer();
    }

    /// <summary>The buffers with every vertex and every index, for shaders to read.</summary>
    internal (int Vertices, int Indices, long Bytes) FullBuffers
    {
        get
        {
            NeedFull();
            return (_vbo, _ebo, Math.Max((long)Vertices.Length * Vertex.SizeInBytes, (_clusterStart + (Clusters?.Indices.Length ?? 0)) * sizeof(uint)));
        }
    }

    /// <summary>The coarsest level whose error stays within <paramref name="maxError"/> model units (0 = full detail).</summary>
    internal int LodFor(float maxError)
    {
        if (maxError <= 0f) return 0;
        int level = 0;
        while (level < _lods.Length && _lods[level].Error * LodScale <= maxError) level++;
        return Streamed != null && level < _firstCoarse ? 0 : level;   // the clusters stand in for the finer ones
    }

    /// <summary>
    /// As <see cref="LodFor"/>, for what cannot draw clusters and can do with less: of a mesh that streams, the finest
    /// level at hand rather than the full mesh.
    /// </summary>
    internal int WholeLodFor(float maxError)
    {
        int level = LodFor(maxError);
        return level == 0 && maxError > 0f && Streamed != null && _firstCoarse <= _lods.Length ? _firstCoarse : level;
    }

    internal int TriangleCount(int level) => (level == 0 ? Indices.Length : _lods[level - 1].Indices.Length) / 3;

    // Every level lives in the same buffers, after the full mesh: its triangles, and the vertices only it has
    private void UploadLods()
    {
        var vertices = Vertices;
        var indices = Indices;
        if (_lods.Length > 0 || Clusters != null)
        {
            var allVertices = new List<Vertex>(Vertices);
            var allIndices = new List<uint>(Indices);
            foreach (var lod in _lods)
            {
                uint shift = (uint)(allVertices.Count - Vertices.Length);
                foreach (uint i in lod.Indices) allIndices.Add(i < Vertices.Length ? i : i + shift);
                allVertices.AddRange(lod.ExtraVertices);
            }
            if (Clusters != null) allIndices.AddRange(Clusters.Indices);
            vertices = allVertices.ToArray();
            indices = allIndices.ToArray();
        }

        GL.BindVertexArray(_vao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * Vertex.SizeInBytes, vertices, BufferUsageHint.StaticDraw);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(uint), indices, BufferUsageHint.StaticDraw);
        GL.BindVertexArray(0);
        if (Skin != null) UploadSkin();
    }

    private void UploadSkin()
    {
        var skin = Skin!.Vertices;
        if (_lods.Any(l => l.ExtraSources.Length > 0))
            skin = skin.Concat(_lods.SelectMany(l => l.ExtraSources.Select(i => Skin.Vertices[i]))).ToArray();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _skinVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, skin.Length * VertexSkin.SizeInBytes, skin, BufferUsageHint.StaticDraw);
    }

    /// <summary>Where a level's indices are, and binds the buffers they are in.</summary>
    private (int count, IntPtr offset) Bind(int level)
    {
        if (Streamed != null && level >= _firstCoarse)
        {
            GL.BindVertexArray(_coarseVao);
            return (_lods[level - 1].Indices.Length, (IntPtr)(_coarseFirst[level] * sizeof(uint)));
        }
        NeedFull();
        GL.BindVertexArray(_vao);
        if (level == 0) return (Indices.Length, IntPtr.Zero);
        long first = Indices.Length;
        for (int i = 0; i < level - 1; i++) first += _lods[i].Indices.Length;
        return (_lods[level - 1].Indices.Length, (IntPtr)(first * sizeof(uint)));
    }

    /// <summary>
    /// A fingerprint of the geometry: meshes with the same vertices and indices share it, however they were made, so
    /// they can be drawn as instances of one another. A mesh edited with <see cref="UpdateVertices"/> gets a key of its own.
    /// </summary>
    internal UInt128 GeometryKey => _geometryKey ??= HashGeometry();

    /// <summary>True once <see cref="UpdateVertices"/> was called: <see cref="GeometryKey"/> then says nothing about the content.</summary>
    internal bool Edited { get; private set; }

    /// <summary>The fingerprint of what the mesh holds now, edited or not: the one a copy loaded from a file will have.</summary>
    internal UInt128 ContentKey => Edited ? HashGeometry() : GeometryKey;

    private UInt128 HashGeometry()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes((int)PrimitiveType));
        hash.AppendData(BitConverter.GetBytes(Vertices.Length));
        hash.AppendData(MemoryMarshal.AsBytes<Vertex>(Vertices));
        hash.AppendData(MemoryMarshal.AsBytes<uint>(Indices));
        return MemoryMarshal.Read<UInt128>(hash.GetHashAndReset());
    }

    /// <summary>Where this mesh came from, as C# code that recreates it (e.g. "Primitives.Cube(1f)"); null if unknown.</summary>
    public string? Origin { get; set; }

    public Mesh(Vertex[] vertices, uint[] indices, PrimitiveType primitiveType = PrimitiveType.Triangles,
        bool generateTangents = false)
    {
        Vertices = vertices;
        Indices = indices;
        PrimitiveType = primitiveType;

        if (generateTangents && primitiveType == PrimitiveType.Triangles)
            GenerateTangents(vertices, indices);

        RecalculateBounds();

        if (Headless) return;
        // A big one is sent when first drawn: it will probably get clusters and stream
        _full = !WantsClusters;
        (_vao, _vbo, _ebo) = _full ? Upload(Vertices, Indices) : Upload(Array.Empty<Vertex>(), Array.Empty<uint>());
    }

    // Kept from before the project was renamed: existing data files start with these bytes.
    private const string DataMagic = "GT67MESH";
    private const int DataVersion = 1;

    /// <summary>
    /// Writes the vertices and indices to a small binary file (header, counts, then the raw data). The Save button
    /// ships one per object that has no model file or recipe, instead of pasting base64 strings into the code.
    /// </summary>
    public void SaveData(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write(DataMagic.ToCharArray());
        writer.Write(DataVersion);
        writer.Write(Vertex.SizeInBytes);
        writer.Write(Vertices.Length);
        writer.Write(Indices.Length);
        writer.Write(MemoryMarshal.AsBytes<Vertex>(Vertices));
        writer.Write(MemoryMarshal.AsBytes<uint>(Indices));
    }

    /// <summary>Loads a mesh written by <see cref="SaveData"/> (a relative path is relative to the executable).</summary>
    public static Mesh LoadData(string path)
    {
        using var reader = new BinaryReader(SecureFile.OpenRead(ModelCache.ResolvePath(path)));
        if (new string(reader.ReadChars(DataMagic.Length)) != DataMagic)
            throw new InvalidDataException($"'{path}' is not a mesh data file.");
        int version = reader.ReadInt32();
        if (version != DataVersion)
            throw new InvalidDataException($"'{path}' has mesh data version {version}, expected {DataVersion}.");
        int vertexSize = reader.ReadInt32();
        if (vertexSize != Vertex.SizeInBytes)
            throw new InvalidDataException($"'{path}' was written with {vertexSize}-byte vertices, expected {Vertex.SizeInBytes}.");
        int vertexCount = reader.ReadInt32(), indexCount = reader.ReadInt32();
        var vertices = MemoryMarshal.Cast<byte, Vertex>(reader.ReadBytes(vertexCount * vertexSize)).ToArray();
        var indices = MemoryMarshal.Cast<byte, uint>(reader.ReadBytes(indexCount * sizeof(uint))).ToArray();
        if (vertices.Length != vertexCount || indices.Length != indexCount)
            throw new InvalidDataException($"'{path}' is truncated.");
        var mesh = new Mesh(vertices, indices);
        mesh.GenerateLods();
        return mesh;
    }

    private static (int VertexArray, int Vertices, int Indices) Upload(Vertex[] vertices, uint[] indices)
    {
        int vao = GL.GenVertexArray(), vbo = GL.GenBuffer(), ebo = GL.GenBuffer();

        GL.BindVertexArray(vao);

        GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * Vertex.SizeInBytes, vertices,
            BufferUsageHint.StaticDraw);

        GL.BindBuffer(BufferTarget.ElementArrayBuffer, ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, indices.Length * sizeof(uint), indices,
            BufferUsageHint.StaticDraw);

        int stride = Vertex.SizeInBytes;
        Attribute(0, 3, nameof(Vertex.Position), stride);
        Attribute(1, 3, nameof(Vertex.Normal), stride);
        Attribute(2, 2, nameof(Vertex.UV), stride);
        Attribute(3, 3, nameof(Vertex.Tangent), stride);
        Attribute(4, 4, nameof(Vertex.Color), stride);

        GL.BindVertexArray(0);
        return (vao, vbo, ebo);
    }

    /// <summary>Makes this a skinned mesh: the GPU moves its vertices with the bones of the object's <see cref="SkeletonPose"/>.</summary>
    public void SetSkin(MeshSkin skin)
    {
        if (skin.Vertices.Length != Vertices.Length) throw new ArgumentException("The skin needs one entry per vertex.", nameof(skin));
        Skin = skin;
        if (Headless) return;

        GL.BindVertexArray(_vao);
        _skinVbo = GL.GenBuffer();
        UploadSkin();   // leaves it bound
        GL.EnableVertexAttribArray(5);
        GL.VertexAttribPointer(5, 4, VertexAttribPointerType.Float, false, VertexSkin.SizeInBytes, 0);
        GL.EnableVertexAttribArray(6);
        GL.VertexAttribPointer(6, 4, VertexAttribPointerType.Float, false, VertexSkin.SizeInBytes, 16);
        GL.BindVertexArray(0);
    }

    /// <summary>Gives the mesh its blend shapes. The model needs a <see cref="Skeleton"/>: the object's pose holds their weights.</summary>
    internal void SetShapes(BlendShape[] shapes)
    {
        if (shapes.Any(s => s.VertexCount != Vertices.Length)) throw new ArgumentException("A shape needs one entry per vertex.", nameof(shapes));
        Shapes = shapes;
    }

    private static void Attribute(int location, int components, string field, int stride)
    {
        int offset = (int)Marshal.OffsetOf<Vertex>(field);
        GL.EnableVertexAttribArray(location);
        GL.VertexAttribPointer(location, components, VertexAttribPointerType.Float, false, stride, offset);
    }

    /// <summary>Recomputes <see cref="Bounds"/> from the current vertex positions.</summary>
    public void RecalculateBounds()
    {
        var bounds = Aabb.Empty;
        foreach (var v in Vertices) bounds = bounds.Encapsulate(v.Position);
        Bounds = bounds.IsValid ? bounds : new Aabb(Vector3.Zero, Vector3.Zero);
    }

    /// <summary>
    /// Uploads the (edited in place) <see cref="Vertices"/> to the GPU and refreshes the bounds. Indices cannot change.
    /// Used by the terrain editor; collision data must be invalidated separately (<see cref="Model.InvalidateCollision"/>).
    /// </summary>
    public void UpdateVertices()
    {
        StopStreaming();
        if (_full)
        {
            GL.BindBuffer(BufferTarget.ArrayBuffer, _vbo);
            GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, Vertices.Length * Vertex.SizeInBytes, Vertices);
        }
        Edited = true;
        Revision++;
        // Not hashed again: the terrain brush lands here every frame, and an edited mesh rarely has a twin
        _geometryKey = MemoryMarshal.Read<UInt128>(Guid.NewGuid().ToByteArray());
        _lods = Array.Empty<MeshLod>();   // made for the old shape
        Clusters = null;
        LevelsKey = null;
        DropClusterBuffer();
        RecalculateBounds();
    }

    public void Draw() => Draw(0);

    /// <summary>Picks the clusters to draw (<see cref="ClusterCut"/>).</summary>
    internal void UpdateCut(ClusterCut cut, Vector3 eye, float allowed, Func<Vector3, float, bool> visible,
        bool cones = false) => cut.Update(Clusters!, _clusterStart, eye, allowed, visible, cones);

    internal void Draw(ClusterCut.Ranges ranges)
    {
        if (ranges.Length == 0) return;
        NeedFull();
        GL.BindVertexArray(_vao);
        GL.MultiDrawElements(PrimitiveType, ranges.Counts, DrawElementsType.UnsignedInt, ranges.Offsets, ranges.Length);
        GL.BindVertexArray(0);
    }

    internal int ClusterBuffer =>
        Streamed != null ? Streamed.ClusterBuffer :
        _clusterBuffer != 0 ? _clusterBuffer : _clusterBuffer = ClusterCuller.Upload(Clusters!, _clusterStart);

    private void DropClusterBuffer()
    {
        if (_clusterBuffer != 0) GL.DeleteBuffer(_clusterBuffer);
        _clusterBuffer = 0;
    }

    /// <summary>
    /// Draws the commands bound to <see cref="BufferTarget.DrawIndirectBuffer"/> (<see cref="ClusterCuller"/>).
    /// </summary>
    /// <param name="most">How many commands the buffer holds room for.</param>
    /// <param name="counted">Draw only as many as the bound parameter buffer says.</param>
    /// <param name="instanced">Take per-copy attributes from the buffer bound to <see cref="BufferTarget.ArrayBuffer"/>.</param>
    /// <param name="commands">Where the commands start in their buffer, in bytes.</param>
    /// <param name="count">Where their number is in the parameter buffer, in bytes.</param>
    internal void DrawIndirect(int most, bool counted, bool instanced, long commands = 0, long count = 0)
    {
        if (Streamed != null)
        {
            Streamed.Streamer.DrawIndirect(most, counted, instanced, commands, count);
            return;
        }
        NeedFull();
        DrawIndirect(_vao, PrimitiveType, DrawElementsType.UnsignedInt, most, counted, instanced, commands, count);
    }

    internal static void DrawIndirect(int vertexArray, PrimitiveType type, DrawElementsType indices, int most, bool counted, bool instanced,
        long commands = 0, long count = 0)
    {
        GL.BindVertexArray(vertexArray);
        if (instanced) BindInstanceAttributes();
        if (counted)
            GL.Arb.MultiDrawElementsIndirectCount(type, indices, (IntPtr)commands, (IntPtr)count, most, 0);
        else
            GL.MultiDrawElementsIndirect(type, indices, (IntPtr)commands, most, 0);
        if (instanced) UnbindInstanceAttributes();
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, 0);
        GL.BindVertexArray(0);
    }

    internal void Draw(int level)
    {
        var (count, offset) = Bind(level);
        GL.DrawElements(PrimitiveType, count, DrawElementsType.UnsignedInt, offset);
        GL.BindVertexArray(0);
    }

    private const int FirstInstanceAttribute = 7, InstanceVectors = 7, DecalAttribute = 14;

    /// <summary>
    /// Draws <paramref name="count"/> copies, reading one <see cref="InstanceData"/> per copy from the buffer bound to
    /// <see cref="BufferTarget.ArrayBuffer"/>.
    /// </summary>
    internal void DrawInstanced(int count, int level = 0)
    {
        var (indexCount, first) = Bind(level);
        BindInstanceAttributes();
        GL.DrawElementsInstanced(PrimitiveType, indexCount, DrawElementsType.UnsignedInt, first, count);
        UnbindInstanceAttributes();
        GL.BindVertexArray(0);
    }

    private static void BindInstanceAttributes()
    {
        int stride = Marshal.SizeOf<InstanceData>();
        int offset = 0;
        for (int i = 0; i < InstanceVectors; i++)
        {
            int location = FirstInstanceAttribute + i;
            int components = i < 4 ? 4 : 3;   // four rows of the model matrix, then three of the normal matrix
            GL.EnableVertexAttribArray(location);
            GL.VertexAttribPointer(location, components, VertexAttribPointerType.Float, false, stride, offset);
            GL.VertexAttribDivisor(location, 1);
            offset += components * sizeof(float);
        }
        GL.EnableVertexAttribArray(DecalAttribute);
        GL.VertexAttribIPointer(DecalAttribute, 2, VertexAttribIntegerType.Int, stride, (IntPtr)offset);
        GL.VertexAttribDivisor(DecalAttribute, 1);
    }

    // Switched off again, so an ordinary draw of this mesh never reads the instance buffer
    private static void UnbindInstanceAttributes()
    {
        for (int location = FirstInstanceAttribute; location <= DecalAttribute; location++) GL.DisableVertexAttribArray(location);
    }

    /// <summary>Per-triangle normal accumulation, producing smooth normals.</summary>
    public static void GenerateNormals(Vertex[] vertices, uint[] indices)
    {
        for (int i = 0; i < vertices.Length; i++) vertices[i].Normal = Vector3.Zero;

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            ref var a = ref vertices[indices[i]];
            ref var b = ref vertices[indices[i + 1]];
            ref var c = ref vertices[indices[i + 2]];
            var n = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            a.Normal += n;
            b.Normal += n;
            c.Normal += n;
        }

        for (int i = 0; i < vertices.Length; i++)
            vertices[i].Normal = vertices[i].Normal.LengthSquared > 0
                ? Vector3.Normalize(vertices[i].Normal)
                : Vector3.UnitY;
    }

    /// <summary>Per-vertex tangents from UV derivatives, orthogonalised against the normal.</summary>
    public static void GenerateTangents(Vertex[] vertices, uint[] indices)
    {
        var tangents = new Vector3[vertices.Length];

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            uint i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            var e1 = vertices[i1].Position - vertices[i0].Position;
            var e2 = vertices[i2].Position - vertices[i0].Position;
            var d1 = vertices[i1].UV - vertices[i0].UV;
            var d2 = vertices[i2].UV - vertices[i0].UV;

            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-12f) continue;

            var t = (e1 * d2.Y - e2 * d1.Y) / det;
            tangents[i0] += t;
            tangents[i1] += t;
            tangents[i2] += t;
        }

        for (int i = 0; i < vertices.Length; i++)
        {
            var n = vertices[i].Normal;
            var t = tangents[i] - n * Vector3.Dot(n, tangents[i]);
            if (t.LengthSquared < 1e-12f)
            {
                // Pick any vector perpendicular to the normal.
                var helper = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
                t = Vector3.Cross(helper, n);
            }
            vertices[i].Tangent = Vector3.Normalize(t);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopStreaming();
        if (Headless) return;
        GL.DeleteVertexArray(_vao);
        GL.DeleteBuffer(_vbo);
        GL.DeleteBuffer(_ebo);
        if (_skinVbo != 0) GL.DeleteBuffer(_skinVbo);
        DropClusterBuffer();
    }
}
