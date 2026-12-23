// Proprietary (ASAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// The scene's triangles on the GPU, for rays in compute shaders (Shaders/triangles.glsl): the <see cref="TriangleTree"/> of
/// every mesh once, and a tree over the objects that use them, made again when anything moves; and what they look like
/// (Shaders/triangle_looks.glsl). For ASAIL (docs/plans/asail.md). In it are the objects of the distance field (<see cref="FieldBodies.Belongs"/>) terrains included.
/// Needs OpenGL 4.3.
/// </summary>
internal sealed class TriangleScene : IDisposable
{
    /// <summary>Levels of the tree over the objects. With a mesh's own they must fit TREE_STACK in triangles.glsl.</summary>
    public const int MaxTopDepth = 20;

    private const int FirstBinding = 2, Bindings = 6;
    private const int LookInterval = 4;                // frames between two looks at the materials
    private const int RestFrames = 10;                 // an edited mesh is taken in again once it holds still for so long
    private const int ForgetFrames = 600;
    private const int MostSentPerFrame = 32 << 20;     // bytes; at least one mesh
    private const long LeastWaste = 16 << 20;          // bytes not in use that are not worth moving the others for
    private const long MostBytes = 1L << 30;           // of nodes, and of triangles

    /// <summary>A mesh on the GPU.</summary>
    private sealed class Slot
    {
        public long NodeStart, TriangleStart;
        public int NodeCount, TriangleCount;
        public long ColorStart;
        public int ColorCount;   // 0, or one per triangle
        public Aabb Bounds;
        public long LastUsed;
        public bool Dropped;
        public long Bytes => (long)NodeCount * TriangleTree.NodeSize + (long)TriangleCount * TriangleTree.TriangleSize + ColorCount * 4L;
    }

    private sealed class Known
    {
        public UInt128 Key;
        public long Since, LastSeen;
        public bool Ready;
        public Slot? Slot;   // of its last shape until the new one is ready; null = none (yet)
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Instance
    {
        public Vector4 ToLocalX, ToLocalY, ToLocalZ;
        public int NodeStart, TriangleStart, Id, Shadow;
    }

    /// <summary>TreeLook in triangle_looks.glsl.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Look(Vector4 Color, Vector4 Glow, Vector2 UvScale, int ColorShift, int Flags);

    /// <summary>A GPU buffer that grows and keeps what is in it.</summary>
    private sealed class Pool
    {
        public int Handle = GL.GenBuffer();
        public long Used, Capacity;

        public void Reserve(long bytes, long most)
        {
            if (bytes <= Capacity) return;
            long capacity = Math.Min(Math.Max(bytes, Capacity + Capacity / 2), most);
            int next = Create(capacity);
            if (Used > 0) Copy(Handle, next, 0, 0, Used);
            GL.DeleteBuffer(Handle);
            (Handle, Capacity) = (next, capacity);
        }

        public static int Create(long bytes)
        {
            int handle = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, handle);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, (IntPtr)bytes, IntPtr.Zero, BufferUsageHint.StaticDraw);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
            return handle;
        }

        public static void Copy(int from, int to, long at, long target, long bytes)
        {
            GL.BindBuffer(BufferTarget.CopyReadBuffer, from);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, to);
            GL.CopyBufferSubData(BufferTarget.CopyReadBuffer, BufferTarget.CopyWriteBuffer, (IntPtr)at, (IntPtr)target, (IntPtr)bytes);
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        }

        public void Append<T>(T[] data, int size) where T : struct
        {
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, Handle);
            GL.BufferSubData(BufferTarget.ShaderStorageBuffer, (IntPtr)Used, (IntPtr)((long)data.Length * size), data);
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
            Used += (long)data.Length * size;
        }
    }

    private readonly TriangleTreeStore _store;
    private readonly Dictionary<UInt128, Slot> _slots = new();
    private readonly Dictionary<Mesh, Known> _known = new();
    private readonly Pool _nodes = new(), _triangles = new(), _colors = new();
    private readonly int _instances = GL.GenBuffer(), _top = GL.GenBuffer(), _looks = GL.GenBuffer();
    private readonly SurfaceTextures? _textures;
    private readonly List<(GameObject Object, Material Part)> _shown = new();
    private List<Look> _look = new(), _lookBefore = new();
    private readonly long _most;
    private List<(Slot Slot, Matrix4 World, bool Shadow)> _placed = new(), _before = new();
    private long _frame, _sent;
    private bool _moved = true, _warned;

    /// <param name="cache">Where the trees of big meshes are kept between runs; null = nowhere.</param>
    /// <param name="shaderDirectory">Null = only where the triangles are, not what they look like.</param>
    public TriangleScene(string? cache, string? shaderDirectory = null)
    {
        if (shaderDirectory != null) _textures = new SurfaceTextures(shaderDirectory);
        _colors.Reserve(64, 64);
        _store = new TriangleTreeStore(cache);
        GL.GetInteger64((GetPName)All.MaxShaderStorageBlockSize, out long block);
        _most = Math.Min(block, MostBytes);
    }

    /// <summary>Parts of objects that rays can meet.</summary>
    public int InstanceCount { get; private set; }

    /// <summary>Their triangles, those of a mesh counted for every object that uses it.</summary>
    public long TriangleCount { get; private set; }

    /// <summary>Video memory in use for meshes, in bytes.</summary>
    public long Bytes => _nodes.Capacity + _triangles.Capacity + _colors.Capacity;

    /// <summary>Meshes on their way.</summary>
    public int Pending { get; private set; }

    /// <summary>
    /// False until every mesh was there once: before that, rays would fly through what is missing and find the sky.
    /// </summary>
    public bool Ready { get; private set; }

    /// <summary>What the last <see cref="Update"/> took on the CPU, in milliseconds.</summary>
    public float UpdateTime { get; private set; }

    /// <summary>Another scene: <see cref="Ready"/> once its meshes are there. Those that both have stay.</summary>
    public void Reset()
    {
        Ready = false;
        _textures?.Clear();
    }

    /// <summary>Follows the scene: call it once a frame before tracing.</summary>
    /// <param name="wait">Take all in at once, however long it takes: for screenshots, films and tests.</param>
    public void Update(IReadOnlyList<GameObject> objects, bool wait)
    {
        long started = Stopwatch.GetTimestamp();
        _frame++;
        _sent = 0;
        Pending = 0;
        _placed.Clear();
        _shown.Clear();
        foreach (var obj in objects)
        {
            if (!FieldBodies.Belongs(obj)) continue;
            Matrix4? world = null;
            foreach (var part in obj.Model.Parts)
            {
                if (!TriangleTree.Suits(part.Mesh) || SlotOf(part.Mesh, wait) is not { } slot) continue;
                slot.LastUsed = _frame;
                _placed.Add((slot, world ??= obj.Transform.WorldMatrix, obj.CastShadow));
                _shown.Add((obj, part.Material));
            }
        }
        Ready |= Pending == 0;
        if (_frame % ForgetFrames == 0)
            foreach (var (mesh, known) in _known.Where(k => _frame - k.Value.LastSeen > ForgetFrames).ToList()) _known.Remove(mesh);

        bool moved = _moved || !CollectionsMarshal.AsSpan(_placed).SequenceEqual(CollectionsMarshal.AsSpan(_before));
        if (moved) SendInstances();
        if (_textures != null && (moved || wait || _frame % LookInterval == 0)) SendLooks();
        _moved = false;
        (_placed, _before) = (_before, _placed);
        UpdateTime = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>Lets a program that includes triangles.glsl trace rays.</summary>
    public void Bind(Shader shader)
    {
        shader.SetInt("uTreeInstances", InstanceCount);
        if (InstanceCount == 0) return;
        int binding = FirstBinding;
        foreach (int buffer in new[] { _looks, _colors.Handle, _nodes.Handle, _triangles.Handle, _instances, _top })
            GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, binding++, buffer);
    }

    /// <summary>The same for triangle_looks.glsl, which reads the textures from a unit of its own.</summary>
    public void BindLooks(Shader shader, int unit)
    {
        shader.SetInt("uTreeTextures", unit);
        GL.ActiveTexture(TextureUnit.Texture0 + unit);
        GL.BindTexture(TextureTarget.Texture2DArray, _textures?.Handle ?? 0);
        GL.ActiveTexture(TextureUnit.Texture0);
    }

    public static void Unbind()
    {
        for (int i = 0; i < Bindings; i++) GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, FirstBinding + i, 0);
    }

    private Slot? SlotOf(Mesh mesh, bool wait)
    {
        var key = mesh.GeometryKey;
        if (!_known.TryGetValue(mesh, out var known)) _known[mesh] = known = new Known { Key = key, Since = _frame - RestFrames };
        known.LastSeen = _frame;
        if (known.Slot is { Dropped: true }) (known.Slot, known.Ready) = (null, false);
        if (known.Key != key) (known.Key, known.Since, known.Ready) = (key, _frame, false);
        if (known.Ready) return known.Slot;

        // One a script or the terrain brush reshapes every frame would be out of date before its tree is built
        if ((!mesh.Edited || wait || _frame - known.Since >= RestFrames) && TryMake(mesh, key, wait, out var slot))
            (known.Slot, known.Ready) = (slot, true);
        else Pending++;
        return known.Slot;
    }

    /// <summary>False if it has to wait. True with no slot if the mesh has no triangles for rays, or there is no room.</summary>
    private bool TryMake(Mesh mesh, UInt128 key, bool wait, out Slot? slot)
    {
        if (_slots.TryGetValue(key, out slot)) return true;
        if (!wait && _sent > MostSentPerFrame) return false;
        if (!_store.Take(mesh, key, wait, out var tree)) return false;
        if (tree == null) return true;

        long nodeBytes = (long)tree.Nodes.Length * TriangleTree.NodeSize, triangleBytes = (long)tree.Triangles.Length * TriangleTree.TriangleSize;
        long waste = _slots.Values.Where(s => s.LastUsed < _frame - 1).Sum(s => s.Bytes);
        bool full = _nodes.Used + nodeBytes > _most || _triangles.Used + triangleBytes > _most;
        if (waste > 0 && (full || (waste > LeastWaste && waste * 2 > _nodes.Used + _triangles.Used))) DropUnused();
        if (_nodes.Used + nodeBytes > _most || _triangles.Used + triangleBytes > _most)
        {
            if (!_warned) Log.Warn("The scene has more triangles than fit on the GPU for rays: some meshes are left out.");
            _warned = true;
            return true;
        }

        slot = new Slot
        {
            NodeStart = _nodes.Used / TriangleTree.NodeSize, NodeCount = tree.Nodes.Length,
            TriangleStart = _triangles.Used / TriangleTree.TriangleSize, TriangleCount = tree.Triangles.Length,
            ColorStart = _colors.Used / sizeof(uint), ColorCount = tree.Colors.Length,
            Bounds = tree.Bounds, LastUsed = _frame,
        };
        _nodes.Reserve(_nodes.Used + nodeBytes, _most);
        _triangles.Reserve(_triangles.Used + triangleBytes, _most);
        _nodes.Append(tree.Nodes, TriangleTree.NodeSize);
        _triangles.Append(tree.Triangles, TriangleTree.TriangleSize);
        if (tree.Colors.Length > 0)
        {
            _colors.Reserve(_colors.Used + tree.Colors.Length * sizeof(uint), _most);
            _colors.Append(tree.Colors, sizeof(uint));
        }
        _slots[key] = slot;
        _sent += slot.Bytes;
        return true;
    }

    /// <summary>Moves the meshes in use together, without the others.</summary>
    private void DropUnused()
    {
        foreach (var (key, slot) in _slots.Where(s => s.Value.LastUsed < _frame - 1).ToList())
        {
            slot.Dropped = true;
            _slots.Remove(key);
        }
        Pack(_nodes, TriangleTree.NodeSize, s => (s.NodeStart, s.NodeCount), (s, at) => s.NodeStart = at);
        Pack(_triangles, TriangleTree.TriangleSize, s => (s.TriangleStart, s.TriangleCount), (s, at) => s.TriangleStart = at);
        Pack(_colors, sizeof(uint), s => (s.ColorStart, s.ColorCount), (s, at) => s.ColorStart = at);
        _moved = true;

        void Pack(Pool pool, int size, Func<Slot, (long Start, int Count)> range, Action<Slot, long> move)
        {
            long total = _slots.Values.Sum(s => (long)range(s).Count * size);
            int next = Pool.Create(Math.Max(total, size));
            long at = 0;
            foreach (var slot in _slots.Values)
            {
                var (start, count) = range(slot);
                if (count > 0) Pool.Copy(pool.Handle, next, start * size, at * size, (long)count * size);
                move(slot, at);
                at += count;
            }
            GL.DeleteBuffer(pool.Handle);
            (pool.Handle, pool.Used, pool.Capacity) = (next, total, Math.Max(total, size));
        }
    }

    private void SendInstances()
    {
        var boxes = new List<Aabb>(_placed.Count);
        var instances = new List<Instance>(_placed.Count);
        TriangleCount = 0;
        for (int i = 0; i < _placed.Count; i++)
        {
            var (slot, world, shadow) = _placed[i];
            var box = slot.Bounds.Transformed(world);
            float determinant = world.Determinant;
            if (!float.IsFinite(determinant) || MathF.Abs(determinant) < 1e-12f || !float.IsFinite(box.Size.LengthSquared)) continue;
            var local = Matrix4.Invert(world);
            boxes.Add(box);
            instances.Add(new Instance
            {
                ToLocalX = local.Column0, ToLocalY = local.Column1, ToLocalZ = local.Column2,
                NodeStart = (int)slot.NodeStart, TriangleStart = (int)slot.TriangleStart, Id = i, Shadow = shadow ? 1 : 0,
            });
            TriangleCount += slot.TriangleCount;
        }
        InstanceCount = instances.Count;
        if (InstanceCount == 0) return;
        var nodes = TriangleTree.BuildNodes(boxes.ToArray(), leafSize: 1, MaxTopDepth, out var order);
        var sorted = new Instance[order.Length];
        for (int i = 0; i < order.Length; i++) sorted[i] = instances[order[i]];
        Send(_instances, sorted);
        Send(_top, nodes);
    }

    /// <summary>What everything in <see cref="_placed"/> looks like, if that changed.</summary>
    private void SendLooks()
    {
        do
        {
            _look.Clear();
            _textures!.Begin();
            for (int i = 0; i < _placed.Count; i++)
            {
                var surface = _shown[i].Object.Surface(_shown[i].Part);
                var slot = _placed[i].Slot;
                _look.Add(new Look(
                    new Vector4(surface.Color.Xyz, _textures.LayerOf(surface.Diffuse)),
                    new Vector4(surface.Emissive, surface.Emissive == Vector3.Zero ? SurfaceTextures.None : _textures.LayerOf(surface.EmissiveMap)),
                    surface.UvScale, (int)(slot.ColorStart - slot.TriangleStart), (surface.Unlit ? 1 : 0) | (slot.ColorCount > 0 ? 2 : 0)));
            }
        }
        while (_textures.MakeRoom());
        _textures.Update();
        if (_look.Count > 0 && !CollectionsMarshal.AsSpan(_look).SequenceEqual(CollectionsMarshal.AsSpan(_lookBefore))) Send(_looks, _look.ToArray());
        (_look, _lookBefore) = (_lookBefore, _look);
    }

    private static void Send<T>(int buffer, T[] data) where T : struct
    {
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, buffer);
        GL.BufferData(BufferTarget.ShaderStorageBuffer, (IntPtr)((long)data.Length * Marshal.SizeOf<T>()), data, BufferUsageHint.StreamDraw);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    public void Dispose()
    {
        _store.Dispose();
        _textures?.Dispose();
        foreach (int buffer in new[] { _nodes.Handle, _triangles.Handle, _colors.Handle, _instances, _top, _looks }) GL.DeleteBuffer(buffer);
    }
}
