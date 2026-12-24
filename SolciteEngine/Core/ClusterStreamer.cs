// Proprietary (SAOS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Collections.Concurrent;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Geometry streaming (SAOS): video memory holds only the clusters the views need, in one pool for all meshes. The
/// coarsest clusters of each mesh are always there. When cluster_cull.comp would draw something finer than there is, it
/// draws what there is and asks for the rest; the list is read back a few frames later without waiting, background
/// threads put the groups together from the mesh in system memory, and they are uploaded a few MB a frame. When the pool
/// is full, the groups unused for longest make room.
/// </summary>
/// <remarks>
/// What is loaded only changes at the start of a frame, so that all its passes see the same surface, apart from
/// <see cref="LoadFor"/>.
/// </remarks>
internal sealed class ClusterStreamer : IDisposable
{
    public const uint NotLoaded = uint.MaxValue;

    private static readonly int Unit = PackedVertex.SizeInBytes;   // the pool is counted in vertices
    private const int FirstPool = 16 << 20;        // bytes
    private const int MostBuilding = 512;          // groups at a time
    private const int PauseFrames = 8;             // before asking again when there was no room
    private const int StrainFrames = 16;           // between two changes of Strain: until the last one has shown
    private const int KeptFrames = 12;             // what was used this recently is not dropped: longer than a read-back takes
    private const int Readbacks = 3;

    private sealed record Built(StreamedMesh Mesh, int Group, byte[]? Data);

    private readonly List<StreamedMesh> _meshes = new();
    private readonly RangeAllocator _pool = new(), _table = new();
    private readonly ConcurrentQueue<Built> _built = new();
    private readonly List<Built> _waiting = new();
    private readonly List<(float Priority, StreamedMesh Mesh, int Group)> _requests = new();
    private uint[] _addresses = Array.Empty<uint>();
    private (int From, int To) _changed = (int.MaxValue, 0);   // of the addresses, not yet on the GPU
    private int _building;
    private long _frame;
    private long _pausedUntil, _strainedAt;
    private int _inUse;   // units
    private bool _full;   // the driver has no more memory to give

    private int _buffer, _vertexArray, _tableBuffer, _staging;
    private readonly (int Buffer, IntPtr Fence, int Count, long Frame)[] _readbacks = new (int, IntPtr, int, long)[Readbacks];
    private uint[] _wanted = Array.Empty<uint>();

    /// <summary>The most a shader can read of one buffer, which the pool must stay within.</summary>
    private readonly long _mostBytes = Math.Min(GL.GetInteger64((GetPName)All.MaxShaderStorageBlockSize), int.MaxValue);

    /// <summary>What the pool may grow to, in MB. The clusters that must always be there may take it further.</summary>
    public int BudgetMegabytes { get; set; } = 512;

    /// <summary>Uploaded a frame at most, in MB.</summary>
    public int UploadMegabytes { get; set; } = 8;

    /// <summary>The meshes that stream (their full buffers are only made when something else needs them).</summary>
    public IReadOnlyList<StreamedMesh> Meshes => _meshes;

    public long PoolBytes => (long)_pool.Capacity * Unit;
    public long UsedBytes => (long)_pool.Used * Unit;

    /// <summary>Groups asked for that are not there yet, a frame or more ago.</summary>
    public int Pending { get; private set; }

    /// <summary>
    /// More than 1 when the pool cannot hold what the view asks for: the error allowed is multiplied by it, so that every
    /// mesh gets a little coarser rather than those that came last staying at their coarsest.
    /// </summary>
    public float Strain { get; private set; } = 1f;

    /// <summary>The pool: vertices, indices and what shaders read, all in one buffer.</summary>
    public int Buffer => _buffer;

    /// <summary>Per group, where it is in the pool; and from <see cref="WantedFirst"/> on, how much it is wanted.</summary>
    public int Table => _tableBuffer;
    public int WantedFirst => _table.Capacity;

    // ---- meshes ----------------------------------------------------------------------------------

    /// <summary>
    /// The mesh's groups in this pool, joining it if needed with its coarsest clusters loaded at once. Null if the mesh
    /// cannot stream. Not in the middle of a frame.
    /// </summary>
    public StreamedMesh? For(Mesh mesh)
    {
        if (mesh.Streamed is { } known)
        {
            if (known.Streamer == this) return known;
            mesh.StopStreaming();   // another renderer's
        }
        if (mesh.Clusters == null || mesh.CannotStream) return null;
        if (!Array.TrueForAll(mesh.Vertices, v => PackedVertex.Fits(v))) return Refuse();

        var streamed = new StreamedMesh(this, mesh) { Since = _frame };
        int first = _table.Take(streamed.Groups.Length);
        if (first < 0)
        {
            GrowTable(streamed.Groups.Length);
            first = _table.Take(streamed.Groups.Length);
        }
        streamed.FirstGroup = first;
        _meshes.Add(streamed);

        var roots = new List<Built>();
        for (int g = 0; g < streamed.Groups.Length; g++)
            if (streamed.Groups[g].Root)
                roots.Add(new Built(streamed, g, StreamedMesh.Build(streamed.Lod, mesh.Vertices, streamed.Groups[g])));
        if (roots.Exists(r => r.Data == null) || !Load(roots, beyondBudget: true))
        {
            Forget(streamed);
            return Refuse();
        }
        streamed.ClusterBuffer = ClusterCuller.Upload(streamed.Lod, 0, streamed);
        mesh.StartStreaming(streamed);
        UploadTable();
        return streamed;

        StreamedMesh? Refuse()
        {
            mesh.CannotStream = true;
            return null;
        }
    }

    /// <summary>Takes a mesh out of the pool (<see cref="StreamedMesh.Dispose"/>).</summary>
    internal void Forget(StreamedMesh mesh)
    {
        if (!_meshes.Remove(mesh)) return;
        for (int g = 0; g < mesh.Groups.Length; g++)
        {
            var group = mesh.Groups[g];
            if (group.State == StreamedMesh.GroupState.Loaded) _pool.Free(group.Address, group.Units);
            SetAddress(mesh.FirstGroup + g, NotLoaded);
        }
        _table.Free(mesh.FirstGroup, mesh.Groups.Length);
        if (mesh.ClusterBuffer != 0) GL.DeleteBuffer(mesh.ClusterBuffer);
        mesh.ClusterBuffer = 0;
    }

    // ---- frames ----------------------------------------------------------------------------------

    /// <summary>Takes in what the GPU asked for and what has been put together since. Before any draw of the frame.</summary>
    public void BeginFrame()
    {
        _frame++;
        foreach (var mesh in _meshes) mesh.Mesh.TrimFullBuffers();
        ReadRequests();
        Ask();

        while (_built.TryDequeue(out var built))
        {
            _building--;
            if (!built.Mesh.Disposed) _waiting.Add(built);
        }
        if (_waiting.Count > 0)
        {
            var batch = new List<Built>();
            long bytes = 0;
            // Coarse first (a coarser group has a higher number), as the finer ones need them
            _waiting.Sort((a, b) => b.Group.CompareTo(a.Group));
            var chosen = new HashSet<(StreamedMesh, int)>();
            _waiting.RemoveAll(w =>
            {
                if (w.Mesh.Disposed) return true;
                if (w.Data != null && bytes > 0 && bytes + w.Data.Length > UploadMegabytes * (1L << 20)) return false;
                bool ready = true, coming = true;
                foreach (int p in w.Mesh.Groups[w.Group].Parents)
                {
                    if (w.Mesh.Groups[p].State == StreamedMesh.GroupState.Loaded || chosen.Contains((w.Mesh, p))) continue;
                    ready = false;
                    coming &= w.Mesh.Groups[p].State == StreamedMesh.GroupState.Building;
                }
                if (w.Data == null || !ready && !coming)
                {
                    w.Mesh.Groups[w.Group].State = StreamedMesh.GroupState.Missing;   // it will be asked for again
                    return true;
                }
                if (!ready) return false;
                batch.Add(w);
                chosen.Add((w.Mesh, w.Group));
                bytes += w.Data.Length;
                return true;
            });
            if (!Load(batch, beyondBudget: false))
            {
                _pausedUntil = _frame + PauseFrames;
                if (_frame >= _strainedAt + StrainFrames) (Strain, _strainedAt) = (MathF.Min(Strain * 1.25f, 64f), _frame);
            }
        }
        if (Strain > 1f && _frame >= _strainedAt + StrainFrames && (long)_inUse * Unit < BudgetMegabytes * (1L << 20) * 7 / 10)
            (Strain, _strainedAt) = (MathF.Max(Strain / 1.1f, 1f), _frame);
        UploadTable();
    }

    /// <summary>Sends off what this frame asked for. After its last draw.</summary>
    public void EndFrame()
    {
        if (_tableBuffer == 0) return;
        for (int i = 0; i < Readbacks; i++)
        {
            ref var slot = ref _readbacks[i];
            if (slot.Fence != IntPtr.Zero) continue;
            int bytes = _table.Capacity * sizeof(uint);
            if (slot.Buffer == 0) slot.Buffer = GL.GenBuffer();
            GL.MemoryBarrier(MemoryBarrierFlags.BufferUpdateBarrierBit);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, slot.Buffer);
            if (slot.Count != _table.Capacity)
                GL.BufferData(BufferTarget.CopyWriteBuffer, bytes, IntPtr.Zero, BufferUsageHint.StreamRead);
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _tableBuffer);
            GL.CopyBufferSubData(BufferTarget.CopyReadBuffer, BufferTarget.CopyWriteBuffer, (IntPtr)(WantedFirst * sizeof(uint)), IntPtr.Zero, bytes);
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
            (slot.Fence, slot.Count, slot.Frame) = (GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None), _table.Capacity, _frame);
            ClearWanted();
            return;
        }
        // All three still on their way: this frame's wishes stay and go with the next one's
    }

    private void ReadRequests()
    {
        for (int i = 0; i < Readbacks; i++)
        {
            ref var slot = ref _readbacks[i];
            if (slot.Fence == IntPtr.Zero) continue;
            var status = GL.ClientWaitSync(slot.Fence, ClientWaitSyncFlags.None, 0L);
            if (status is not (WaitSyncStatus.AlreadySignaled or WaitSyncStatus.ConditionSatisfied)) continue;
            GL.DeleteSync(slot.Fence);
            slot.Fence = IntPtr.Zero;
            if (_wanted.Length < slot.Count) _wanted = new uint[slot.Count];
            GL.BindBuffer(BufferTarget.CopyReadBuffer, slot.Buffer);
            GL.GetBufferSubData(BufferTarget.CopyReadBuffer, IntPtr.Zero, slot.Count * sizeof(uint), _wanted);
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);

            _requests.Clear();
            _inUse = 0;
            foreach (var mesh in _meshes)
            {
                if (mesh.Since > slot.Frame || mesh.FirstGroup + mesh.Groups.Length > slot.Count) continue;
                for (int g = 0; g < mesh.Groups.Length; g++)
                {
                    uint wanted = _wanted[mesh.FirstGroup + g];
                    if (wanted != 0) mesh.Groups[g].LastUsed = _frame;
                    if (mesh.Groups[g] is { State: StreamedMesh.GroupState.Loaded } there && there.LastUsed >= _frame - KeptFrames) _inUse += there.Units;
                    if (wanted > 1 && mesh.Groups[g].State != StreamedMesh.GroupState.Loaded)
                        _requests.Add((BitConverter.UInt32BitsToSingle(wanted), mesh, g));
                }
            }
            Pending = _requests.Count;
        }
    }

    /// <summary>Has the groups asked for put together in the background, those whose lack shows most first.</summary>
    private void Ask()
    {
        if (_requests.Count == 0 || _frame < _pausedUntil) return;
        _requests.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        foreach (var (_, mesh, g) in _requests)
        {
            if (_building + _waiting.Count >= MostBuilding) break;
            if (!mesh.Disposed) Ask(mesh, g);
        }
        _requests.Clear();
    }

    private void Ask(StreamedMesh mesh, int g)
    {
        var group = mesh.Groups[g];
        if (group.State != StreamedMesh.GroupState.Missing) return;
        foreach (int parent in group.Parents) Ask(mesh, parent);
        group.State = StreamedMesh.GroupState.Building;
        group.LastUsed = _frame;
        _building++;
        Task.Run(() =>
        {
            byte[]? data = null;
            try { if (!mesh.Disposed) data = StreamedMesh.Build(mesh.Lod, mesh.Mesh.Vertices, group); }
            finally { _built.Enqueue(new Built(mesh, g, data)); }
        });
    }

    /// <summary>
    /// Loads everything a copy of the mesh seen from <paramref name="eye"/> needs, now: for renders and screenshots, which
    /// must not show anything coarser on its way. Safe in the middle of a frame, as nothing is dropped and what is drawn
    /// already did not lack any of it.
    /// </summary>
    /// <param name="eye">The camera, in the mesh's own space.</param>
    /// <param name="allowed">The error allowed per unit of distance.</param>
    public void LoadFor(StreamedMesh mesh, Vector3 eye, float allowed)
    {
        var batch = new List<Built>();
        var chosen = new HashSet<int>();
        void Choose(int g)
        {
            if (mesh.Groups[g].State == StreamedMesh.GroupState.Loaded || !chosen.Add(g)) return;
            foreach (int parent in mesh.Groups[g].Parents) Choose(parent);
            batch.Add(new Built(mesh, g, null));   // after its parents
        }
        for (int g = 0; g < mesh.Groups.Length; g++)
        {
            ref readonly var c = ref mesh.Lod.Clusters[mesh.Groups[g].Clusters[0]];
            // A little more than the shader, which rounds in its own way
            if (c.ParentError * 1.001f > allowed * MathF.Max((eye - c.ParentCenter).Length - c.ParentRadius, 0f)) Choose(g);
        }
        if (batch.Count == 0) return;
        var data = new byte[batch.Count][];
        Parallel.For(0, data.Length, i => data[i] = StreamedMesh.Build(mesh.Lod, mesh.Mesh.Vertices, mesh.Groups[batch[i].Group])!);
        for (int i = 0; i < data.Length; i++) batch[i] = batch[i] with { Data = data[i] };
        Load(batch, beyondBudget: true, evict: false);
        UploadTable();
    }

    // ---- the pool --------------------------------------------------------------------------------

    /// <summary>
    /// Puts groups in the pool, in the order given (parents first). One there is no room for is left out, and with it
    /// those that need it. False if any was.
    /// </summary>
    private bool Load(List<Built> batch, bool beyondBudget, bool evict = true)
    {
        if (batch.Count == 0) return true;
        bool all = true;
        var copies = new List<(byte[] Data, int Address)>();
        long total = 0;
        foreach (var (mesh, g, data) in batch)
        {
            var group = mesh.Groups[g];
            if (group.State == StreamedMesh.GroupState.Loaded) continue;   // LoadFor was faster
            int units = data == null ? 0 : data.Length / Unit;
            int address = data == null || !Array.TrueForAll(group.Parents, p => mesh.Groups[p].State == StreamedMesh.GroupState.Loaded)
                ? -1 : Take(units, beyondBudget, evict);
            if (address >= 0 && !Array.TrueForAll(group.Parents, p => mesh.Groups[p].State == StreamedMesh.GroupState.Loaded))
            {
                // Making room for it dropped one of its own parents: the pool is too small for what the view wants
                _pool.Free(address, units);
                address = -1;
            }
            if (address < 0)
            {
                group.State = StreamedMesh.GroupState.Missing;
                all = false;
                continue;
            }
            (group.State, group.Address, group.Units, group.LastUsed) = (StreamedMesh.GroupState.Loaded, address, units, _frame);
            foreach (int parent in group.Parents) mesh.Groups[parent].LoadedFiner++;
            SetAddress(mesh.FirstGroup + g, (uint)address);
            copies.Add((data!, address));
            total += data!.Length;
        }
        if (copies.Count == 0) return all;

        // Through a buffer of its own: written straight into the pool, the driver might wait for the frames still using it
        if (_staging == 0) _staging = GL.GenBuffer();
        for (int next = 0; next < copies.Count;)
        {
            int start = next;
            int bytes = 0;
            while (next < copies.Count && (next == start || bytes + (long)copies[next].Data.Length <= 64 << 20)) bytes += copies[next++].Data.Length;
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _staging);
            GL.BufferData(BufferTarget.CopyReadBuffer, bytes, IntPtr.Zero, BufferUsageHint.StreamDraw);
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, _buffer);
            int at = 0;
            for (int i = start; i < next; i++)
            {
                var (data, address) = copies[i];
                GL.BufferSubData(BufferTarget.CopyReadBuffer, (IntPtr)at, data.Length, data);
                at += data.Length;
            }
            at = 0;
            for (int i = start; i < next; i++)
            {
                var (data, address) = copies[i];
                GL.CopyBufferSubData(BufferTarget.CopyReadBuffer, BufferTarget.CopyWriteBuffer, (IntPtr)at, (IntPtr)((long)address * Unit), data.Length);
                at += data.Length;
            }
        }
        GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        return all;
    }

    private int Take(int units, bool beyondBudget, bool evict)
    {
        int address = _pool.Take(units);
        if (address >= 0) return address;
        if (Grow(units, BudgetMegabytes * (1L << 20))) return _pool.Take(units);
        while (evict && Evict(units))
            if ((address = _pool.Take(units)) >= 0) return address;
        return beyondBudget && Grow(units, _mostBytes) ? _pool.Take(units) : -1;
    }

    /// <summary>
    /// Drops the groups unused for longest that nothing finer rests on, at least <paramref name="units"/> of them and a
    /// good part of the pool, so that this is not done for every group loaded. False if there was nothing to drop.
    /// </summary>
    private bool Evict(int units)
    {
        var old = new List<(StreamedMesh Mesh, int Group)>();
        foreach (var mesh in _meshes)
            for (int g = 0; g < mesh.Groups.Length; g++)
                if (mesh.Groups[g] is { State: StreamedMesh.GroupState.Loaded, Root: false, LoadedFiner: 0 } group && group.LastUsed < _frame - KeptFrames)
                    old.Add((mesh, g));
        if (old.Count == 0) return false;
        old.Sort((a, b) => a.Mesh.Groups[a.Group].LastUsed.CompareTo(b.Mesh.Groups[b.Group].LastUsed));
        int wanted = Math.Max(units, _pool.Capacity / 32);
        foreach (var (mesh, g) in old)
        {
            if (wanted <= 0) break;
            var group = mesh.Groups[g];
            wanted -= group.Units;
            _pool.Free(group.Address, group.Units);
            (group.State, group.Address) = (StreamedMesh.GroupState.Missing, -1);
            SetAddress(mesh.FirstGroup + g, NotLoaded);
            foreach (int p in group.Parents)
            {
                var parent = mesh.Groups[p];
                parent.LoadedFiner--;
                parent.LastUsed = Math.Max(parent.LastUsed, group.LastUsed);   // it was in use for as long
            }
        }
        return true;
    }

    /// <summary>Makes the pool larger, to at most <paramref name="most"/> bytes, for <paramref name="units"/> more in one piece.</summary>
    private bool Grow(int units, long most)
    {
        most = Math.Min(most, _mostBytes) / Unit;
        long needed = (long)_pool.Capacity + units;
        if (needed > most || _full) return false;
        int capacity = (int)Math.Min(Math.Max(needed, Math.Max(_pool.Capacity * 2L, FirstPool / Unit)), most);

        while (GL.GetError() != ErrorCode.NoError) { }
        int buffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, buffer);
        GL.BufferData(BufferTarget.CopyWriteBuffer, (IntPtr)((long)capacity * Unit), IntPtr.Zero, BufferUsageHint.StaticDraw);
        if (GL.GetError() == ErrorCode.OutOfMemory)
        {
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
            GL.DeleteBuffer(buffer);
            _full = true;
            Log.Warn($"Geometry streaming: no more video memory, the pool stays at {PoolBytes >> 20} MB.");
            return false;
        }
        if (_buffer != 0)
        {
            GL.BindBuffer(BufferTarget.CopyReadBuffer, _buffer);
            GL.CopyBufferSubData(BufferTarget.CopyReadBuffer, BufferTarget.CopyWriteBuffer, IntPtr.Zero, IntPtr.Zero, (IntPtr)PoolBytes);
            GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
            GL.DeleteBuffer(_buffer);
        }
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        _buffer = buffer;
        _pool.Grow(capacity);
        MakeVertexArray();
        return true;
    }

    private void MakeVertexArray()
    {
        if (_vertexArray == 0) _vertexArray = GL.GenVertexArray();
        GL.BindVertexArray(_vertexArray);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _buffer);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, _buffer);
        // PackedVertex, for lit.vert and depth.vert
        Attribute(0, 3, VertexAttribPointerType.Float, false, 0);
        Attribute(1, 3, VertexAttribPointerType.Short, true, 12);
        Attribute(2, 2, VertexAttribPointerType.Float, false, 24);
        Attribute(3, 3, VertexAttribPointerType.Short, true, 18);
        Attribute(4, 4, VertexAttribPointerType.UnsignedShort, true, 32);
        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

        static void Attribute(int location, int components, VertexAttribPointerType type, bool normalized, int offset)
        {
            GL.EnableVertexAttribArray(location);
            GL.VertexAttribPointer(location, components, type, normalized, Unit, offset);
        }
    }

    /// <summary>As <see cref="Mesh.DrawIndirect"/>, from the pool.</summary>
    public void DrawIndirect(int most, bool counted, bool instanced, long commands = 0, long count = 0) =>
        Mesh.DrawIndirect(_vertexArray, PrimitiveType.Triangles, DrawElementsType.UnsignedShort, most, counted, instanced, commands, count);

    // ---- the tables ------------------------------------------------------------------------------

    private void SetAddress(int at, uint address)
    {
        _addresses[at] = address;
        _changed = (Math.Min(_changed.From, at), Math.Max(_changed.To, at + 1));
    }

    private void UploadTable()
    {
        if (_changed.To <= _changed.From) return;
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, _tableBuffer);
        GL.BufferSubData(BufferTarget.CopyWriteBuffer, (IntPtr)(_changed.From * sizeof(uint)),
            (_changed.To - _changed.From) * sizeof(uint), ref _addresses[_changed.From]);
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        _changed = (int.MaxValue, 0);
    }

    /// <summary>Room for more groups. What was asked for this far into the frame is forgotten, and asked for again.</summary>
    private void GrowTable(int groups)
    {
        int old = _table.Capacity;
        int capacity = Math.Max(Math.Max(old * 2, old + groups), 4096);
        _table.Grow(capacity);
        Array.Resize(ref _addresses, capacity);
        Array.Fill(_addresses, NotLoaded, old, capacity - old);
        if (_tableBuffer == 0) _tableBuffer = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, _tableBuffer);
        GL.BufferData(BufferTarget.CopyWriteBuffer, capacity * 2 * sizeof(uint), IntPtr.Zero, BufferUsageHint.DynamicCopy);
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
        _changed = (0, capacity);
        ClearWanted();
    }

    private void ClearWanted()
    {
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, _tableBuffer);
        GL.ClearBufferSubData(BufferTarget.CopyWriteBuffer, PixelInternalFormat.R32ui, (IntPtr)(_table.Capacity * sizeof(uint)),
            (IntPtr)(_table.Capacity * sizeof(uint)), PixelFormat.RedInteger, PixelType.UnsignedInt, (IntPtr)0);
        GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
    }

    /// <summary>Gives everything back: the meshes draw from buffers of their own again.</summary>
    public void Clear()
    {
        foreach (var mesh in _meshes.ToArray()) mesh.Mesh.StopStreaming();
        foreach (int buffer in new[] { _buffer, _tableBuffer, _staging })
            if (buffer != 0) GL.DeleteBuffer(buffer);
        for (int i = 0; i < Readbacks; i++)
        {
            if (_readbacks[i].Fence != IntPtr.Zero) GL.DeleteSync(_readbacks[i].Fence);
            if (_readbacks[i].Buffer != 0) GL.DeleteBuffer(_readbacks[i].Buffer);
            _readbacks[i] = default;
        }
        if (_vertexArray != 0) GL.DeleteVertexArray(_vertexArray);
        _buffer = _tableBuffer = _staging = _vertexArray = 0;
        _pool.Reset();
        _table.Reset();
        _addresses = Array.Empty<uint>();
        _changed = (int.MaxValue, 0);
        _waiting.Clear();
        _requests.Clear();
        Pending = 0;
        (_pausedUntil, _strainedAt, _inUse, Strain) = (0, 0, 0, 1f);
        _full = false;
    }

    public void Dispose() => Clear();
}
