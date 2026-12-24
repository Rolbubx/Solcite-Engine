// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The clusters of big meshes picked on the GPU (OpenGL 4.3): for every draw a compute shader runs
/// <see cref="ClusterLod.Select"/>'s test on each cluster of each copy, leaves out those outside the pass's view, and
/// writes the commands of one <c>glMultiDrawElementsIndirect</c>. The detail follows the camera in every pass, as on the
/// CPU; only what is out of view depends on the pass. The CPU does a few operations per copy, whatever the mesh's size.
/// </summary>
/// <remarks>
/// Occlusion, in the camera's own view, takes two passes over the same draws in the same order
/// (<see cref="BeginEarly"/>, <see cref="BeginLate"/>): first what last frame's Hi-Z pyramid does not hide, then,
/// against the pyramid of that, what was left aside and does show. Nothing is read back.
/// </remarks>
internal sealed class ClusterCuller : IDisposable
{
    private const int CommandBytes = 5 * sizeof(uint);
    private const BufferTarget ParameterBuffer = (BufferTarget)0x80EE;   // GL_PARAMETER_BUFFER, of ARB_indirect_parameters
    private const int Readbacks = 3;
    private const int MostEntries = 4096;          // early draws a frame; later ones are not tested
    private const int MostRejected = 1 << 22;      // clusters listed for the late pass a frame (8 bytes each)
    private const int HiZUnit = 80;                // above every unit the materials and the engine use

    private enum Mode { Everything, Early, Late, Shading }   // cluster_cull.comp's uMode, which knows the first three

    /// <summary>One early draw: where its rejected clusters are listed, and room for how many (0 = not tested).</summary>
    private readonly record struct Entry(int First, int Room);

    /// <summary>One cluster as cluster_cull.comp reads it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuCluster
    {
        public Vector4 Sphere, Parent, Bounds;
        public float Error, ParentError;
        public uint First, Count;
        public Vector4 Cone;   // xyz = axis of its triangles' normals, w = cutoff
        public uint Group, Finer, BaseVertex;
        public float LongestEdge;
    }

    /// <summary>One copy of a mesh as cluster_cull.comp reads it: everything in the mesh's own space.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CullInstance
    {
        public Vector4 Eye;   // w = the error allowed per unit of distance
        public Vector4 Plane0, Plane1, Plane2, Plane3, Plane4, Plane5;
        public Matrix4 Occlusion;   // mesh space to the clip space of the pyramid tested against
        public Vector4 Facing;      // x = 1 unless the copy is mirrored, which turns its triangles round; y = its largest scale
        public Matrix4 Clip;        // mesh space to the clip space of the pass
    }

    /// <summary>The culler of the frame being drawn; null outside of one, or when clusters are picked on the CPU.</summary>
    public static ClusterCuller? Current { get; set; }

    private readonly Shader _shader;
    private readonly bool _countedDraws;
    private int _instances, _attributes, _commands, _counters;
    private long _commandBytes;
    private CullInstance[] _cull = new CullInstance[16];
    private readonly (int Buffer, IntPtr Fence)[] _readbacks = new (int, IntPtr)[Readbacks];

    private Vector3 _eye;
    private float _allowed;
    private bool _frustum;
    private Matrix4 _view;

    private Mode _mode;
    private OcclusionCuller.Pyramid? _pyramid;
    private readonly List<Entry> _entries = new();
    private int _next, _rejectedUsed, _rejectedWanted, _rejected, _rejectedRoom, _entryBuffer;

    public ClusterCuller(string shaderDirectory)
    {
        _shader = Shader.Compute(Path.Combine(shaderDirectory, "cluster_cull.comp"));
        // Without it, the commands not written stay zero and are sent to the GPU anyway
        _countedDraws = HasExtension("GL_ARB_indirect_parameters");
    }

    public Shader Shader => _shader;

    /// <summary>Draw with the number of commands the compute shader wrote (false: draw them all, empty ones too).</summary>
    public bool CountedDraws => _countedDraws && !ForceAllCommands;

    /// <summary>
    /// The most commands one dispatch may write (20 bytes each). Copies beyond that go in further dispatches, so the
    /// buffer can never run over, which would leave holes. Lowered by tests only.
    /// </summary>
    internal int MostCommands { get; set; } = 1 << 20;

    /// <summary>For tests: behave as on a driver without ARB_indirect_parameters.</summary>
    internal bool ForceAllCommands { get; set; }

    /// <summary>Of <see cref="Triangles"/>, those the software rasterizer drew.</summary>
    public int SoftwareTriangles { get; private set; }

    /// <summary>
    /// Set while the camera's own opaque objects are drawn: gets the clusters whose triangles are small on screen, and
    /// must then be told to draw them (<see cref="BeginShading"/>). Null: the graphics card draws everything.
    /// </summary>
    public SoftwareRasterizer? Software { get; private set; }

    private float _near;

    /// <summary>For renders: load whatever a draw needs before it is drawn.</summary>
    public bool LoadEverything { get; set; }

    /// <summary>Set while the camera's own view is drawn: its triangles are the ones counted.</summary>
    public bool Counting { get; set; }

    /// <summary>Triangles of the camera's view drawn from clusters, a frame or two ago (the GPU is never waited for).</summary>
    public int Triangles { get; private set; }

    /// <param name="eye">The camera, in the world.</param>
    /// <param name="allowed">The error allowed per unit of distance.</param>
    /// <param name="frustumCulling">Leave out the clusters outside each pass's view.</param>
    public void BeginFrame(Vector3 eye, float allowed, bool frustumCulling)
    {
        (_eye, _allowed, _frustum) = (eye, allowed, frustumCulling);
        Counting = false;
        ConeCulling = false;
    }

    /// <summary>
    /// Set while drawing what must not be tested for occlusion: a shader of the user's may move vertices out of their
    /// cluster's bounds. Such draws take no part in the late pass, so the caller must skip them there.
    /// </summary>
    public bool Untested { get; set; }

    /// <summary>
    /// Set while the camera's own view is drawn: clusters that only show their backs are left out, wherever back faces
    /// are not drawn (not for double-sided objects, custom shaders or mirrored copies).
    /// </summary>
    public bool ConeCulling { get; set; }

    /// <summary>True in a pass that repeats draws, late or to shade: only those by clusters belong in it.</summary>
    public bool ClustersOnly => _mode is Mode.Late or Mode.Shading;

    /// <summary>True when the early pass listed clusters that may yet have to be drawn.</summary>
    public bool HasRejected => _rejectedUsed > 0;

    /// <summary>True when the early pass drew anything that could be tested: a pyramid is worth keeping.</summary>
    public bool HasClusters => _entries.Count > 0;

    /// <summary>
    /// Starts the early pass. Draws from here on leave aside what <paramref name="previous"/>, last frame's pyramid,
    /// hides; without one (first frame, resized window) everything is drawn.
    /// </summary>
    public void BeginEarly(OcclusionCuller.Pyramid? previous)
    {
        _mode = Mode.Early;
        _pyramid = previous;
        _entries.Clear();
        _rejectedUsed = 0;

        // Grown between frames only: a new buffer would lose the lists of this one
        if (_rejected == 0) _rejected = GL.GenBuffer();
        MakeEntries();
        int wanted = Math.Clamp(_rejectedWanted, 1 << 18, MostRejected);
        if (wanted > _rejectedRoom)
        {
            _rejectedRoom = Math.Max(wanted, Math.Min(_rejectedRoom * 2, MostRejected));
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _rejected);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, _rejectedRoom * 2 * sizeof(uint), IntPtr.Zero, BufferUsageHint.DynamicCopy);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        }
        _rejectedWanted = 0;
    }

    /// <summary>
    /// Starts the late pass, against <paramref name="current"/>, the pyramid of what the early one drew. The caller
    /// draws the same clustered things again, in the same order.
    /// </summary>
    public void BeginLate(OcclusionCuller.Pyramid current)
    {
        _mode = Mode.Late;
        _pyramid = current;
        _next = 0;
    }

    /// <summary>From here on, clusters with small triangles go to <paramref name="software"/>, which has begun its frame.</summary>
    public void BeginSoftware(SoftwareRasterizer software, float near)
    {
        (Software, _near) = (software, near);
        MakeEntries();
        software.BeginPass();
    }

    /// <summary>
    /// Has the software rasterizer draw what it was given since it was last asked. The caller then repeats the same
    /// draws, in the same order, with <see cref="SoftwareRasterizer.Lit"/>. False if there is nothing to repeat.
    /// </summary>
    public bool BeginShading(Matrix4 view, Matrix4 projection)
    {
        if (Software is not { HasEntries: true }) return false;
        Software.Rasterize(view, projection, _entryBuffer);
        _mode = Mode.Shading;
        return true;
    }

    /// <summary>After the repeated draws. <see cref="BeginLate"/> may follow, with a list of its own.</summary>
    public void EndShading()
    {
        _mode = Mode.Everything;
        GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit | MemoryBarrierFlags.BufferUpdateBarrierBit);
        Software?.BeginPass();
        _softwareEntries = 0;
    }

    public void EndSoftware()
    {
        Software = null;
        _softwareEntries = 0;
    }

    private int _softwareEntries;

    // ---- the depth prepass: what it picks is drawn again, lit ----

    private const long MostKept = 128L << 20;   // bytes
    private enum Keeping { No, Keep, Repeat }

    /// <summary>One draw of the depth prepass: where its commands are kept, right after their number.</summary>
    private readonly record struct Kept(long Count, long Commands, int Most);

    private readonly List<Kept> _keptDraws = new();
    private readonly int _alignment = Math.Max(GL.GetInteger(GetPName.ShaderStorageBufferOffsetAlignment), sizeof(uint));
    private Keeping _keeping;
    private int _kept, _nextKept;
    private long _keptBytes, _keptUsed, _drawFrom;

    /// <summary>
    /// The video memory the commands of <paramref name="copies"/> copies with <paramref name="clusters"/> clusters in all
    /// take at most, however they are split into draws; 0 if it is too much to keep them.
    /// </summary>
    public long KeepingBytes(long clusters, long copies)
    {
        long bytes = clusters * CommandBytes + copies * 2 * _alignment;
        return bytes <= MostKept ? bytes : 0;
    }

    /// <summary>
    /// Keeps the commands of every draw from here on (but <see cref="Untested"/> ones), so that <see cref="BeginRepeating"/>
    /// can draw the same clusters again. Picking them twice could give two answers: which clusters still fit on the software
    /// rasterizer's list depends on the order the GPU gets to them.
    /// </summary>
    public void BeginKeeping(long bytes)
    {
        _keeping = Keeping.Keep;
        _keptDraws.Clear();
        _keptUsed = 0;
        if (bytes <= _keptBytes) return;
        _keptBytes = Math.Max(bytes, Math.Min(_keptBytes * 2, MostKept));
        if (_kept == 0) _kept = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _kept);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, (IntPtr)_keptBytes, IntPtr.Zero, BufferUsageHint.DynamicCopy);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    public void EndKeeping() => _keeping = Keeping.No;

    /// <summary>From here on the caller repeats the draws made since <see cref="BeginKeeping"/>, in the same order.</summary>
    public void BeginRepeating() => (_keeping, _nextKept) = (Keeping.Repeat, 0);

    private bool Repeating => _keeping == Keeping.Repeat && !Untested;

    private void Repeat(Mesh mesh, Shader shader, bool instanced)
    {
        var draw = _keptDraws[_nextKept++];
        shader.Use();
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, _kept);
        if (CountedDraws) GL.BindBuffer(ParameterBuffer, _kept);
        mesh.DrawIndirect(draw.Most, CountedDraws, instanced, draw.Commands, draw.Count);
    }

    /// <summary>Takes the room for one more draw.</summary>
    private Kept Keep(int most)
    {
        long commands = (_keptUsed + sizeof(uint) + _alignment - 1) / _alignment * _alignment;
        var draw = new Kept(commands - sizeof(uint), commands, most);
        _keptUsed = commands + (long)most * CommandBytes;
        if (_keptUsed > _keptBytes) throw new InvalidOperationException("The depth prepass drew more clusters than it announced.");
        _keptDraws.Add(draw);
        return draw;
    }

    private void MakeEntries()
    {
        if (_entryBuffer != 0) return;
        _entryBuffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _entryBuffer);
        // One for each early draw, then two for each software one
        GL.BufferData(BufferTarget.ShaderStorageBuffer, MostEntries * 3 * 4 * sizeof(uint), IntPtr.Zero, BufferUsageHint.DynamicCopy);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    /// <summary>Back to drawing everything picked (every pass but the camera's opaque objects).</summary>
    public void EndOcclusion()
    {
        _mode = Mode.Everything;
        Untested = false;
    }

    /// <summary>The view-projection of the pass whose objects are drawn next.</summary>
    public void SetPass(Matrix4 viewProjection) => _view = viewProjection;

    /// <summary>
    /// Draws one copy, with <paramref name="shader"/> already told its matrix. False if it cannot be picked this way (a
    /// copy scaled flat): the caller draws it whole (in the late pass it is already drawn, and this says true).
    /// </summary>
    /// <param name="solid">No pixel of it is cut away: the software rasterizer may draw it.</param>
    public bool Draw(Mesh mesh, in Matrix4 model, Shader shader, bool solid = false)
    {
        if (!Describe(model, out _cull[0])) return ClustersOnly;
        if (_mode == Mode.Shading)
        {
            Software!.Shade();
            return true;
        }
        if (Repeating)
        {
            Repeat(mesh, shader, instanced: false);
            return true;
        }
        var software = SoftwareEntry(mesh, 1, solid);
        if (software != null) Software!.AddCopy(model);
        if (!Run(mesh, 1, software)) return true;
        shader.Use();
        mesh.DrawIndirect(Commands(mesh.Clusters!, 1), CountedDraws, instanced: false, _drawFrom);
        return true;
    }

    /// <summary>Draws many copies of one mesh, their attributes taken from <paramref name="copies"/>.</summary>
    public void DrawInstanced(Mesh mesh, ReadOnlySpan<InstanceData> copies, Shader shader, bool solid = false)
    {
        var lod = mesh.Clusters!;
        int chunk = Math.Max(1, MostCommands / lod.Clusters.Length);
        if (_attributes == 0) _attributes = GL.GenBuffer();
        for (int first = 0; first < copies.Length; first += chunk)
        {
            if (_mode == Mode.Shading)
            {
                Software!.Shade();
                continue;
            }
            var part = copies.Slice(first, Math.Min(chunk, copies.Length - first));
            if (Repeating)
            {
                SendAttributes(part);
                Repeat(mesh, shader, instanced: true);
                continue;
            }
            if (_cull.Length < part.Length) _cull = new CullInstance[Math.Max(part.Length, _cull.Length * 2)];
            // A copy scaled flat has no inverse: it has nothing to show either, and gets no command
            for (int i = 0; i < part.Length; i++)
                if (!Describe(part[i].Model, out _cull[i])) _cull[i] = Nothing;

            var software = SoftwareEntry(mesh, part.Length, solid);
            if (software != null)
                foreach (ref readonly var copy in part) Software!.AddCopy(copy);
            if (!Run(mesh, part.Length, software)) continue;
            shader.Use();
            SendAttributes(part);
            mesh.DrawIndirect(Commands(lod, part.Length), CountedDraws, instanced: true, _drawFrom);
        }
    }

    // Leaves the buffer bound, for the draw to read
    private void SendAttributes(ReadOnlySpan<InstanceData> copies)
    {
        GL.BindBuffer(BufferTarget.ArrayBuffer, _attributes);
        GL.BufferData(BufferTarget.ArrayBuffer, copies.Length * Marshal.SizeOf<InstanceData>(),
            ref MemoryMarshal.GetReference(copies), BufferUsageHint.StreamDraw);
    }

    /// <summary>The draw's place on the software rasterizer's list (null: nothing goes to it now).</summary>
    private SoftwareRasterizer.Entry? SoftwareEntry(Mesh mesh, int copies, bool solid)
    {
        if (Software == null || Untested) return null;
        int index = _softwareEntries++;
        var entry = Software.Add(mesh, solid && index < MostEntries, MostEntries + index * 2, Commands(mesh.Clusters!, copies),
            GL.IsEnabled(EnableCap.CullFace));
        if (entry.Room == 0) return entry;
        // No groups and nothing listed yet, on no part of the screen. Here, as a late draw may have nothing to run at all
        var header = new uint[] { 0, 1, 1, 0, uint.MaxValue, uint.MaxValue, 0, 0 };
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _entryBuffer);
        GL.BufferSubData(BufferTarget.ShaderStorageBuffer, (IntPtr)(entry.Header * 4 * sizeof(uint)), 8 * sizeof(uint), header);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        return entry;
    }

    private bool Run(Mesh mesh, int copies, SoftwareRasterizer.Entry? software)
    {
        if (mesh.Streamed is { } streamed)
            for (int i = 0; i < copies; i++)
                if (LoadEverything) streamed.Streamer.LoadFor(streamed, _cull[i].Eye.Xyz, _allowed);
                else _cull[i].Eye.W *= streamed.Streamer.Strain;
        return Run(mesh.Clusters!, mesh.ClusterBuffer, copies, mesh.Streamed, software);
    }

    private int Commands(ClusterLod lod, int copies) => lod.Clusters.Length * copies;

    // Every plane rejects everything
    private static readonly CullInstance Nothing = new() { Plane0 = new Vector4(0f, 0f, 0f, float.MinValue) };

    /// <summary>The camera and the pass's view as one copy of a mesh sees them.</summary>
    private bool Describe(in Matrix4 model, out CullInstance instance)
    {
        if (!Describe(model, _view, _eye, _allowed, _frustum, out instance)) return false;
        if (_mode != Mode.Everything && _pyramid is { } pyramid) instance.Occlusion = model * pyramid.ViewProjection;
        return true;
    }

    internal static bool Describe(in Matrix4 model, in Matrix4 viewProjection, Vector3 eye, float allowed, bool frustum,
        out CullInstance instance)
    {
        instance = default;
        if (MathF.Abs(model.Determinant) < 1e-12f) return false;
        instance.Eye = new Vector4(Vector3.TransformPosition(eye, Matrix4.Invert(model)), allowed);
        var scale = model.ExtractScale();
        instance.Facing = new Vector4(model.Determinant > 0f ? 1f : 0f, MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)), 0f, 0f);
        instance.Clip = model * viewProjection;
        if (!frustum) return true;   // planes of zeros keep everything

        var m = viewProjection;
        Vector4 x = m.Column0, y = m.Column1, z = m.Column2, w = m.Column3;
        instance.Plane0 = Local(model, w + x);
        instance.Plane1 = Local(model, w - x);
        instance.Plane2 = Local(model, w + y);
        instance.Plane3 = Local(model, w - y);
        instance.Plane4 = Local(model, w + z);
        instance.Plane5 = Local(model, w - z);
        return true;

        // world = local * model, so dot(world, plane) = dot(local, model * plane)
        static Vector4 Local(in Matrix4 model, Vector4 plane)
        {
            var local = Vector4.TransformColumn(model, plane);
            float length = local.Xyz.Length;
            return length > 0f ? local / length : local;
        }
    }

    /// <summary>A mesh's clusters in the layout the shader reads, in a new buffer.</summary>
    /// <param name="first">Where the clusters' indices start in the mesh's index buffer.</param>
    /// <param name="streamed">When they are drawn from the pool: the indices then start in that of their group.</param>
    internal static int Upload(ClusterLod lod, long first, StreamedMesh? streamed = null)
    {
        var data = new GpuCluster[lod.Clusters.Length];
        for (int i = 0; i < data.Length; i++)
        {
            ref readonly var c = ref lod.Clusters[i];
            data[i] = new GpuCluster
            {
                Sphere = new Vector4(c.Center, c.Radius), Parent = new Vector4(c.ParentCenter, c.ParentRadius),
                Bounds = new Vector4(c.BoundsCenter, c.BoundsRadius),
                Error = c.Error, ParentError = MathF.Min(c.ParentError, float.MaxValue),   // no infinities in the shader
                First = (uint)(streamed?.FirstInGroup[i] ?? first + c.First), Count = (uint)c.Count,
                Cone = new Vector4(c.ConeAxis, c.ConeCutoff),
                Group = (uint)c.Group, Finer = (uint)c.Finer, LongestEdge = c.LongestEdge,   // -1 = NotLoaded
                BaseVertex = streamed == null ? 0u : (uint)StreamedMesh.IndexUnits(streamed.Groups[c.Group].IndexCount),
            };
        }
        int buffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, data.Length * Marshal.SizeOf<GpuCluster>(), data, BufferUsageHint.StaticDraw);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        return buffer;
    }

    /// <summary>
    /// Writes the commands for the first <paramref name="copies"/> of <see cref="_cull"/> and leaves them bound to be
    /// drawn. False if there is nothing to draw (a late draw with nothing listed).
    /// </summary>
    private bool Run(ClusterLod lod, int clusters, int copies, StreamedMesh? streamed = null, SoftwareRasterizer.Entry? software = null)
    {
        var mode = Untested ? Mode.Everything : _mode;
        var entry = default(Entry);
        int index = 0;
        if (mode == Mode.Early)
        {
            // Every early draw takes a place, tested or not: the late pass finds its own by order
            index = _entries.Count;
            int room = Commands(lod, copies);
            _rejectedWanted += room;
            if (_pyramid != null && index < MostEntries && room <= _rejectedRoom - _rejectedUsed)
            {
                entry = new Entry(_rejectedUsed, room);
                _rejectedUsed += room;
            }
            else mode = Mode.Everything;
            _entries.Add(entry);
        }
        else if (mode == Mode.Late)
        {
            index = _next++;
            if (index >= _entries.Count || _entries[index].Room < Commands(lod, copies)) return false;
            entry = _entries[index];
        }

        if (_instances == 0)
        {
            _instances = GL.GenBuffer();
            _commands = GL.GenBuffer();
            _counters = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _counters);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, 3 * sizeof(uint), new uint[3], BufferUsageHint.DynamicCopy);
        }

        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _instances);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, copies * Marshal.SizeOf<CullInstance>(), _cull, BufferUsageHint.StreamDraw);

        long bytes = (long)Commands(lod, copies) * CommandBytes;
        var kept = _keeping == Keeping.Keep && !Untested ? Keep(Commands(lod, copies)) : (Kept?)null;
        int target = kept != null ? _kept : _commands;
        _drawFrom = kept?.Commands ?? 0;
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, target);
        if (kept == null && bytes > _commandBytes)
        {
            _commandBytes = Math.Max(bytes, Math.Min(_commandBytes * 2, (long)MostCommands * CommandBytes));
            GL.BufferData(BufferTarget.ShaderStorageBuffer, (IntPtr)_commandBytes, IntPtr.Zero, BufferUsageHint.DynamicCopy);
        }
        uint zero = 0;
        if (!CountedDraws)
            GL.ClearBufferSubData(BufferTarget.ShaderStorageBuffer, PixelInternalFormat.R32ui, (IntPtr)_drawFrom, (IntPtr)bytes,
                PixelFormat.RedInteger, PixelType.UnsignedInt, (IntPtr)0);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _counters);
        GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, sizeof(uint), ref zero);
        if (mode == Mode.Early)
        {
            var header = new uint[] { 0, 1, 1, 0 };   // no groups and nothing listed yet
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _entryBuffer);
            GL.BufferSubData(BufferTarget.ShaderStorageBuffer, (IntPtr)(index * 4 * sizeof(uint)), 4 * sizeof(uint), header);
        }
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);

        _shader.Use();
        _shader.SetInt("uMode", (int)mode);
        _shader.SetInt("uClusterCount", lod.Clusters.Length);
        if (mode != Mode.Everything) UsePyramid(entry, index);
        _shader.SetBool("uSoftware", software is { Room: > 0 });
        if (software is { Room: > 0 } entered) UseSoftware(entered);
        _shader.SetBool("uStreamed", streamed != null);
        if (streamed != null)
        {
            _shader.SetInt("uGroupFirst", streamed.FirstGroup);
            _shader.SetInt("uWantedFirst", streamed.Streamer.WantedFirst);
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 7, streamed.Streamer.Table);
        }
        _shader.SetBool("uCountTriangles", Counting);
        // The culling state is the draw's own, already set: both sides drawn = nothing may be left out for facing away
        _shader.SetBool("uCones", ConeCulling && !Untested && GL.IsEnabled(EnableCap.CullFace));
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 0, clusters);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _instances);
        GL.BindBufferRange(BufferRangeTarget.ShaderStorageBuffer, 2, target, (IntPtr)_drawFrom, (IntPtr)bytes);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 3, _counters);
        if (mode == Mode.Late)
        {
            // As many groups as the early pass listed clusters for, which the CPU never learns
            GL.BindBuffer(BufferTarget.DispatchIndirectBuffer, _entryBuffer);
            GL.DispatchComputeIndirect((IntPtr)(index * 4 * sizeof(uint)));
            GL.BindBuffer(BufferTarget.DispatchIndirectBuffer, 0);
        }
        else GL.DispatchCompute((lod.Clusters.Length + 63) / 64, copies, 1);
        GL.MemoryBarrier(MemoryBarrierFlags.ShaderStorageBarrierBit | MemoryBarrierFlags.CommandBarrierBit |
                         MemoryBarrierFlags.BufferUpdateBarrierBit);
        for (int i = 0; i < 8; i++) GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, i, 0);

        if (kept is { } draw && CountedDraws)
        {
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _counters);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, _kept);
            GL.CopyBufferSubData(BufferTarget.CopyReadBuffer, BufferTarget.CopyWriteBuffer, IntPtr.Zero, (IntPtr)draw.Count, sizeof(uint));
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        }
        GL.BindBuffer(BufferTarget.DrawIndirectBuffer, target);
        if (CountedDraws) GL.BindBuffer(ParameterBuffer, _counters);
        return true;
    }

    private void UseSoftware(in SoftwareRasterizer.Entry entry)
    {
        _shader.SetInt("uSoftwareEntry", entry.Header);
        _shader.SetInt("uRecordFirst", entry.FirstRecord);
        _shader.SetInt("uRecordRoom", entry.Room);
        _shader.SetInt("uSoftwareCopy", entry.FirstCopy);
        _shader.SetFloat("uSoftwareScale", PixelsPerUnit / Software!.TrianglePixels);
        _shader.SetFloat("uSoftwareNear", _near);
        _shader.SetVector2("uSoftwareScreen", Software.Screen);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 5, _entryBuffer);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 6, Software.Records);
    }

    /// <summary>How many pixels something one unit large takes at a distance of one.</summary>
    public float PixelsPerUnit { get; set; }

    private void UsePyramid(in Entry entry, int index)
    {
        var pyramid = _pyramid!.Value;
        _shader.SetInt("uEntry", index);
        _shader.SetInt("uRejectedFirst", entry.First);
        _shader.SetInt("uHiZ", HiZUnit);
        _shader.SetVector2("uScreen", pyramid.Screen);
        _shader.SetVector2("uHiZSize0", pyramid.Size0);
        _shader.SetInt("uLevels", pyramid.Levels);
        _shader.SetFloat("uNear", pyramid.Near);
        _shader.SetFloat("uFar", pyramid.Far);
        GL.ActiveTexture(TextureUnit.Texture0 + HiZUnit);
        GL.BindTexture(TextureTarget.Texture2D, pyramid.Texture);
        GL.ActiveTexture(TextureUnit.Texture0);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 4, _rejected);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 5, _entryBuffer);
    }

    /// <summary>Takes in the triangle count of an earlier frame and sends off this one's.</summary>
    public void EndFrame()
    {
        if (_counters == 0) return;
        int free = -1;
        for (int i = 0; i < Readbacks; i++)
        {
            var (buffer, fence) = _readbacks[i];
            if (fence != IntPtr.Zero)
            {
                var status = GL.ClientWaitSync(fence, ClientWaitSyncFlags.None, 0L);
                if (status is not (WaitSyncStatus.AlreadySignaled or WaitSyncStatus.ConditionSatisfied)) continue;
                var counts = new uint[2];
                GL.BindBuffer(BufferTarget.CopyReadBuffer, buffer);
                GL.GetBufferSubData(BufferTarget.CopyReadBuffer, IntPtr.Zero, 2 * sizeof(uint), counts);
                (Triangles, SoftwareTriangles) = ((int)counts[0], (int)counts[1]);
                GL.DeleteSync(fence);
                _readbacks[i].Fence = IntPtr.Zero;
            }
            free = i;
        }

        GL.BindBuffer(BufferTarget.CopyReadBuffer, _counters);
        if (free >= 0)
        {
            if (_readbacks[free].Buffer == 0)
            {
                _readbacks[free].Buffer = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.CopyWriteBuffer, _readbacks[free].Buffer);
                GL.BufferData(BufferTarget.CopyWriteBuffer, 2 * sizeof(uint), IntPtr.Zero, BufferUsageHint.StreamRead);
            }
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, _readbacks[free].Buffer);
            GL.CopyBufferSubData(BufferTarget.CopyReadBuffer, BufferTarget.CopyWriteBuffer, (IntPtr)sizeof(uint), IntPtr.Zero, 2 * sizeof(uint));
            _readbacks[free].Fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
        }
        GL.BufferSubData(BufferTarget.CopyReadBuffer, (IntPtr)sizeof(uint), 2 * sizeof(uint), new uint[2]);
        GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
    }

    /// <summary>For tests: the commands of one copy, as (first index, index count) pairs.</summary>
    internal List<(uint First, uint Count)> Select(ClusterLod lod, int clusters, in CullInstance instance)
    {
        _cull[0] = instance;
        Run(lod, clusters, 1);
        uint count = 0;
        GL.BindBuffer(BufferTarget.CopyReadBuffer, _counters);
        GL.GetBufferSubData(BufferTarget.CopyReadBuffer, IntPtr.Zero, sizeof(uint), ref count);
        // Without a count the commands not written are zero, after those that are
        var data = new uint[count * 5];
        GL.BindBuffer(BufferTarget.CopyReadBuffer, _commands);
        if (count > 0) GL.GetBufferSubData(BufferTarget.CopyReadBuffer, IntPtr.Zero, data.Length * sizeof(uint), data);
        GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
        var result = new List<(uint, uint)>((int)count);
        for (int i = 0; i < data.Length; i += 5) result.Add((data[i + 2], data[i]));
        return result;
    }

    private static bool HasExtension(string name)
    {
        GL.GetInteger(GetPName.NumExtensions, out int count);
        for (int i = 0; i < count; i++)
            if (GL.GetString(StringNameIndexed.Extensions, i) == name) return true;
        return false;
    }

    public void Dispose()
    {
        if (Current == this) Current = null;
        _shader.Dispose();
        foreach (var buffer in new[] { _instances, _attributes, _commands, _counters, _rejected, _entryBuffer, _kept })
            if (buffer != 0) GL.DeleteBuffer(buffer);
        foreach (var (buffer, fence) in _readbacks)
        {
            if (fence != IntPtr.Zero) GL.DeleteSync(fence);
            if (buffer != 0) GL.DeleteBuffer(buffer);
        }
    }
}
