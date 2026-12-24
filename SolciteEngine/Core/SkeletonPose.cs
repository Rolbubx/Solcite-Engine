using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The pose of one object using a skinned model: the local transform of every node, and from it the matrices the GPU skins
/// with. Starts in the pose the model was made in; an <see cref="Scripting.Animator"/> moves it.
/// </summary>
public sealed class SkeletonPose
{
    private readonly Model _model;
    private readonly Matrix4[] _local;
    private readonly Matrix4[] _global;
    private readonly float[]?[] _partBones;   // per model part: the bone matrices, 16 floats each (null for a part without a skin)
    private readonly ShapeMix?[] _shapes;      // per model part: the blend shapes it shows (null for a part without any)
    private readonly Dictionary<string, float> _held = new();   // the shapes a script or the Inspector set, over the animation
    private bool _dirty = true;        // the node matrices are out of date
    private bool _bonesDirty = true;   // the bone matrices are
    private Matrix4[]? _sway;        // extra turn of each node about its own origin, in its parent's model-space axes
    private bool[]? _swayed;
    private Matrix4[]? _bindGlobal;
    private Matrix4[]? _reach;       // the same kind of turn, made by inverse kinematics on top of the rest
    private bool[]? _reached;

    public SkeletonPose(Model model)
    {
        _model = model;
        Skeleton = model.Skeleton ?? throw new ArgumentException("The model has no skeleton.", nameof(model));
        _local = (Matrix4[])Skeleton.BindLocal.Clone();
        _global = new Matrix4[Skeleton.Count];
        _partBones = new float[model.Parts.Count][];
        _shapes = model.Parts.Select(p => p.Mesh.Shapes.Length > 0 ? new ShapeMix(p.Mesh) : null).ToArray();
        Update();
    }

    public Skeleton Skeleton { get; }

    /// <summary>Counts the times the pose changed.</summary>
    internal int Revision { get; private set; }

    /// <summary>Puts every node back in the pose the model was made in.</summary>
    public void Reset()
    {
        Array.Copy(Skeleton.BindLocal, _local, _local.Length);
        foreach (var mix in _shapes) mix?.Reset();
        _dirty = true;
    }

    /// <summary>Sets the transform of a node relative to its parent.</summary>
    public void SetLocal(int node, Matrix4 local)
    {
        _local[node] = local;
        _dirty = true;
    }

    public void SetLocal(int node, Vector3 position, Quaternion rotation, Vector3 scale) => SetLocal(node, Skeleton.Compose(position, rotation, scale));

    /// <summary>
    /// Turns a node about its own origin on top of whatever pose it has (the wind, see <see cref="FoliageSway"/>).
    /// <paramref name="turn"/> is a rotation in model space; it stays until replaced or <see cref="ClearSway"/>.
    /// </summary>
    internal void SetSway(int node, Matrix4 turn)
    {
        _sway ??= new Matrix4[Skeleton.Count];
        _swayed ??= new bool[Skeleton.Count];

        // The node turns in its parent's space: express the model-space rotation there
        int parent = Skeleton.Parents[node];
        if (parent >= 0)
        {
            var frame = new Matrix4(new Matrix3(BindGlobal(parent)));
            turn = frame * turn * Matrix4.Invert(frame);
        }
        _sway[node] = turn;
        _swayed[node] = true;
        _dirty = true;
    }

    /// <summary>Removes every turn set by <see cref="SetSway"/>.</summary>
    internal void ClearSway()
    {
        if (_swayed == null) return;
        _sway = null;
        _swayed = null;
        _dirty = true;
    }

    /// <summary>
    /// Turns a node, and everything that hangs on it, about its own origin on top of the pose it has (inverse kinematics).
    /// <paramref name="turn"/> is a rotation in model space. Turns add up until <see cref="ClearReach"/>; the animation
    /// underneath is left alone. Call <see cref="UpdateNodes"/> to see the result.
    /// </summary>
    internal void Reach(int node, Matrix3 turn)
    {
        UpdateNodes();
        _reach ??= new Matrix4[Skeleton.Count];
        _reached ??= new bool[Skeleton.Count];

        var local = new Matrix4(turn);
        int parent = Skeleton.Parents[node];
        if (parent >= 0)
        {
            var frame = new Matrix3(_global[parent]);
            if (MathF.Abs(frame.Determinant) < 1e-20f) return;   // scaled down to nothing: there is no direction to turn in
            local = new Matrix4(frame * turn * Matrix3.Invert(frame));
        }
        _reach[node] = _reached[node] ? _reach[node] * local : local;
        _reached[node] = true;
        _dirty = true;
    }

    /// <summary>Removes every turn made by <see cref="Reach"/> (each frame, before inverse kinematics works on the new pose).</summary>
    internal void ClearReach()
    {
        if (_reached == null) return;
        _reach = null;
        _reached = null;
        _dirty = true;
    }

    /// <summary>A node's matrix in the pose the model was made in, relative to the model's origin.</summary>
    internal Matrix4 BindGlobal(int node)
    {
        if (_bindGlobal == null)
        {
            _bindGlobal = new Matrix4[Skeleton.Count];
            for (int i = 0; i < _bindGlobal.Length; i++)
                _bindGlobal[i] = Skeleton.Parents[i] < 0 ? Skeleton.BindLocal[i] : Skeleton.BindLocal[i] * _bindGlobal[Skeleton.Parents[i]];
        }
        return _bindGlobal[node];
    }

    private Matrix4 Posed(int node)
    {
        var local = _local[node];
        bool swayed = _swayed != null && _swayed[node], reached = _reached != null && _reached[node];
        if (!swayed && !reached) return local;
        var origin = local.Row3;
        local.Row3 = new Vector4(0f, 0f, 0f, 1f);
        if (swayed) local *= _sway![node];
        if (reached) local *= _reach![node];
        local.Row3 = origin;
        return local;
    }

    /// <summary>Where a node is, relative to the model's origin (the pose as of the last <see cref="Update"/>).</summary>
    public Matrix4 NodeMatrix(int node) => _global[node];

    /// <summary>Recomputes the node and bone matrices after the local transforms changed (does nothing if they did not).</summary>
    public void Update()
    {
        UpdateShapes();
        UpdateNodes();
        if (!_bonesDirty) return;
        _bonesDirty = false;
        Revision++;

        var parts = _model.Parts;
        for (int p = 0; p < parts.Count; p++)
        {
            var skin = parts[p].Mesh.Skin;
            if (skin == null) continue;
            var bones = _partBones[p] ??= new float[skin.BoneNodes.Length * 16];
            for (int b = 0; b < skin.BoneNodes.Length; b++)
            {
                var m = skin.BoneOffsets[b] * _global[skin.BoneNodes[b]];
                int o = b * 16;
                bones[o] = m.M11; bones[o + 1] = m.M12; bones[o + 2] = m.M13; bones[o + 3] = m.M14;
                bones[o + 4] = m.M21; bones[o + 5] = m.M22; bones[o + 6] = m.M23; bones[o + 7] = m.M24;
                bones[o + 8] = m.M31; bones[o + 9] = m.M32; bones[o + 10] = m.M33; bones[o + 11] = m.M34;
                bones[o + 12] = m.M41; bones[o + 13] = m.M42; bones[o + 14] = m.M43; bones[o + 15] = m.M44;
            }
        }
    }

    // ---- blend shapes ----------------------------------------------------------------------------

    /// <summary>The shapes set by hand and their weights: they stay whatever the animation does.</summary>
    internal IReadOnlyDictionary<string, float> HeldShapes => _held;

    /// <summary>
    /// Shows <paramref name="weight"/> of the blend shape called <paramref name="name"/> (0 none, 1 all of it), whatever the
    /// animation asks for, until <see cref="ClearBlendShape"/>. False if the model has no such shape.
    /// </summary>
    public bool SetBlendShape(string name, float weight)
    {
        if (!_model.BlendShapes.Contains(name) || !float.IsFinite(weight)) return false;
        _held[name] = weight;
        UpdateShapes();
        return true;
    }

    /// <summary>Gives a shape back to the animation.</summary>
    public void ClearBlendShape(string name)
    {
        if (_held.Remove(name)) UpdateShapes();
    }

    /// <summary>Gives every shape back to the animation.</summary>
    public void ClearBlendShapes()
    {
        _held.Clear();
        UpdateShapes();
    }

    /// <summary>How much of a shape shows (0 if the model has no such shape).</summary>
    public float BlendShapeWeight(string name)
    {
        for (int p = 0; p < _shapes.Length; p++)
        {
            int shape = _shapes[p] == null ? -1 : Array.FindIndex(_model.Parts[p].Mesh.Shapes, s => s.Name == name);
            if (shape >= 0) return _shapes[p]!.Shown[shape];
        }
        return 0f;
    }

    /// <summary>Moves what a clip shows towards its keys: all the way with <paramref name="share"/> 1. Two clips' shares add up.</summary>
    internal void AnimateShapes(AnimationClip clip, float time, float share)
    {
        foreach (var track in clip.Shapes)
            for (int s = 0; s < track.Shapes.Length; s++)
            {
                float weight = track.Sample(s, time);
                int shape = track.Shapes[s];
                foreach (int part in track.Parts)
                    if (_shapes[part] is { } mix) mix.Weights[shape] += (weight - _model.Parts[part].Mesh.Shapes[shape].DefaultWeight) * share;
            }
    }

    private void UpdateShapes()
    {
        bool changed = false;
        foreach (var mix in _shapes) if (mix != null) changed |= mix.Update(_held);
        if (changed) Revision++;
    }

    /// <summary>Makes the blend shapes of a model part ready to draw; false if it shows none.</summary>
    internal bool BindShapes(int part) => _shapes[part] is { } mix && mix.Bind();

    internal ShapeMix? ShapesOf(int part) => _shapes[part];

    /// <summary>Frees what it keeps on the GPU (made again if it is drawn after all).</summary>
    internal void Release()
    {
        foreach (var mix in _shapes) mix?.Dispose();
    }

    /// <summary>Recomputes the node matrices only; the bone matrices follow at the next <see cref="Update"/>.</summary>
    internal void UpdateNodes()
    {
        if (!_dirty) return;
        _dirty = false;
        _bonesDirty = true;
        var parents = Skeleton.Parents;
        for (int i = 0; i < _local.Length; i++)
            _global[i] = parents[i] < 0 ? Posed(i) : Posed(i) * _global[parents[i]];
    }

    /// <summary>The bone matrices to upload for model part <paramref name="part"/> (null if it is not skinned).</summary>
    internal float[]? BonesOf(int part) => _partBones[part];
}
