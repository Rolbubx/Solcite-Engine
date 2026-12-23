using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>What differs between the copies of one instanced draw (lit.vert and depth.vert, locations 7 to 14).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct InstanceData
{
    public Matrix4 Model;          // locations 7..10
    public Matrix3 NormalMatrix;   // locations 11..13
    public Vector2i DecalMask;     // location 14
}

/// <summary>
/// GPU instancing: collects the objects of one pass and draws those that would send the GPU the same mesh, material,
/// culling and reflection probe in a single <c>glDrawElementsInstanced</c> call. Objects are grouped by the geometry's
/// content, so two cubes built separately still share a batch. A part that has no twin is drawn the ordinary way.
/// </summary>
/// <remarks>
/// Skinned and animated models, custom shaders and wireframe objects are never batched; transparent objects and
/// overlays must keep their order, so the renderer does not offer them.
/// </remarks>
internal sealed class InstanceBatcher : IDisposable
{
    /// <summary>What the copies of a batch must have in common. Depth passes use only the fields their shader reads.</summary>
    internal readonly record struct Key(
        UInt128 Geometry, int Lod, SurfaceState Surface, bool CullFace, bool ReceiveShadow, ReflectionProbe? Probe,
        bool Clusters = false);

    internal sealed class Batch
    {
        public Key Key;
        public Mesh Mesh = null!;
        public readonly List<InstanceData> Instances = new();
    }

    private readonly Dictionary<Key, Batch> _batches = new();
    private readonly List<Batch> _order = new();   // in the order first seen: the renderer adds near to far
    private readonly Stack<Batch> _pool = new();
    private int _buffer;

    /// <summary>The batches waiting to be drawn.</summary>
    internal IReadOnlyList<Batch> Pending => _order;

    /// <summary>Whether the object can go through the batcher at all.</summary>
    public static bool CanBatch(GameObject obj) =>
        obj is { Visible: true, Enabled: true, IsDestroyed: false, Wireframe: false, HiddenShape: false, IsPuddle: false } &&
        obj.Material.CustomShader.Length == 0 && obj.Model.Skeleton == null &&
        !obj.HasCuts;   // its own choice of clusters: drawn by itself

    /// <summary>Queues every part of the object for the lit shader. False if it has to be drawn on its own.</summary>
    /// <param name="doubleSided">Draws both sides whatever <see cref="GameObject.CullFace"/> says.</param>
    public bool Add(GameObject obj, ReflectionProbe? probe, bool doubleSided = false)
    {
        if (!CanBatch(obj)) return false;
        var data = obj.InstanceData();
        bool late = ClusterCuller.Current is { ClustersOnly: true };
        foreach (var part in obj.Model.Parts)
        {
            bool clusters = obj.UsesGpuClusters(part.Mesh);
            if (late && !clusters) continue;   // drawn already
            Queue(new Key(part.Mesh.GeometryKey, clusters ? 0 : part.Mesh.LodFor(obj.LodError), obj.Surface(part.Material), obj.CullFace && !doubleSided,
                obj.ReceiveShadow, probe, clusters), part.Mesh, data);
        }
        return true;
    }

    /// <summary>
    /// Queues every part of the object for a depth-only pass. <paramref name="culling"/> is true when the pass honours
    /// <see cref="GameObject.CullFace"/> (the shadow passes draw both sides of everything).
    /// </summary>
    public bool AddDepth(GameObject obj, bool culling)
    {
        if (!CanBatch(obj)) return false;
        var data = obj.InstanceData();
        foreach (var part in obj.Model.Parts)
        {
            // Only a cut-out surface needs its texture for depth; everything else with the same mesh merges
            var surface = default(SurfaceState);
            var full = obj.Surface(part.Material);
            if (full.Diffuse != null)
                surface = surface with { Diffuse = full.Diffuse, AlphaCutoff = full.AlphaCutoff, UvScale = full.UvScale };
            bool clusters = obj.UsesGpuClusters(part.Mesh);
            Queue(new Key(part.Mesh.GeometryKey, clusters ? 0 : part.Mesh.LodFor(obj.LodError), surface, culling && obj.CullFace, false, null,
                clusters), part.Mesh, data);
        }
        return true;
    }

    private void Queue(in Key key, Mesh mesh, in InstanceData data)
    {
        if (!_batches.TryGetValue(key, out var batch))
        {
            batch = _pool.Count > 0 ? _pool.Pop() : new Batch();
            batch.Key = key;
            batch.Mesh = mesh;
            _batches.Add(key, batch);
            _order.Add(batch);
        }
        batch.Instances.Add(data);
    }

    /// <summary>Draws and forgets the queued lit batches. Returns the number of draw calls.</summary>
    /// <param name="shader">The lit program, in use and with the frame's uniforms set.</param>
    /// <param name="useProbe">Gives the shader a batch's reflection probe (null when the pass has none).</param>
    /// <param name="instanced">How many mesh copies went through instanced calls.</param>
    public int Draw(Shader shader, Action<ReflectionProbe?>? useProbe, out int instanced)
    {
        int draws = _order.Count;
        instanced = 0;
        if (draws > 0) shader.SetSkinned(false);
        foreach (var batch in _order)
        {
            useProbe?.Invoke(batch.Key.Probe);
            SetCulling(batch.Key.CullFace);
            batch.Key.Surface.Apply(shader);
            shader.SetBool("uReceiveShadow", batch.Key.ReceiveShadow);

            if (batch.Instances.Count == 1)
            {
                var data = batch.Instances[0];
                shader.SetMatrix4("uModel", data.Model);
                shader.SetMatrix3("uNormalMatrix", data.NormalMatrix);
                shader.SetVector2i("uDecalMask", data.DecalMask);
                DrawOne(shader, batch);
            }
            else
            {
                DrawInstances(shader, batch);
                instanced += batch.Instances.Count;
            }
        }
        Clear();
        return draws;
    }

    /// <summary>Draws and forgets the queued depth batches.</summary>
    /// <param name="shader">The depth program, in use.</param>
    /// <param name="culling">Sets face culling per batch; false leaves the pass's own setting alone.</param>
    public void DrawDepth(Shader shader, bool culling)
    {
        if (_order.Count > 0) shader.SetSkinned(false);
        foreach (var batch in _order)
        {
            if (culling) SetCulling(batch.Key.CullFace);
            var surface = batch.Key.Surface;
            shader.SetBool("uCutout", surface.Diffuse != null);
            if (surface.Diffuse != null)
            {
                shader.SetFloat("uAlphaCutoff", surface.AlphaCutoff);
                shader.SetVector2("uUvScale", surface.UvScale);
                surface.Diffuse.Bind(TextureUnit.Texture0);
            }

            if (batch.Instances.Count == 1)
            {
                shader.SetMatrix4("uModel", batch.Instances[0].Model);
                DrawOne(shader, batch);
            }
            else
            {
                DrawInstances(shader, batch);
            }
        }
        Clear();
    }

    private static void SetCulling(bool cull)
    {
        if (cull)
        {
            GL.Enable(EnableCap.CullFace);
            GL.CullFace(TriangleFace.Back);
        }
        else
        {
            GL.Disable(EnableCap.CullFace);
        }
    }

    private static void DrawOne(Shader shader, Batch batch)
    {
        if (batch.Key.Clusters && ClusterCuller.Current is { } culler && culler.Draw(batch.Mesh, batch.Instances[0].Model, shader, batch.Key.Surface.IsSolid)) return;
        batch.Mesh.Draw(batch.Key.Lod);
    }

    private void DrawInstances(Shader shader, Batch batch)
    {
        if (batch.Key.Clusters && ClusterCuller.Current is { } culler)
        {
            shader.SetBool("uInstanced", true);
            culler.DrawInstanced(batch.Mesh, CollectionsMarshal.AsSpan(batch.Instances), shader, batch.Key.Surface.IsSolid);
            shader.SetBool("uInstanced", false);
            return;
        }

        if (_buffer == 0) _buffer = GL.GenBuffer();
        var instances = CollectionsMarshal.AsSpan(batch.Instances);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _buffer);
        GL.BufferData(BufferTarget.ArrayBuffer, instances.Length * Marshal.SizeOf<InstanceData>(),
            ref MemoryMarshal.GetReference(instances), BufferUsageHint.StreamDraw);

        shader.SetBool("uInstanced", true);
        batch.Mesh.DrawInstanced(instances.Length, batch.Key.Lod);
        shader.SetBool("uInstanced", false);   // everything else draws one object at a time
    }

    private void Clear()
    {
        foreach (var batch in _order)
        {
            batch.Instances.Clear();
            batch.Key = default;   // no stale references to textures or probes
            batch.Mesh = null!;
            _pool.Push(batch);
        }
        _order.Clear();
        _batches.Clear();
    }

    public void Dispose()
    {
        if (_buffer != 0) GL.DeleteBuffer(_buffer);
        _buffer = 0;
    }
}
