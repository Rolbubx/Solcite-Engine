using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Scripting;

/// <summary>
/// Plays the animations of a skinned model (an FBX, glTF or DAE with bones) on its object: walk, run, idle... Switching
/// from one to another cross-fades them. The clips come with the model file; <see cref="Clips"/> lists their names.
/// The skinning itself runs on the GPU.
/// </summary>
/// <example>
/// <code>
/// public class Hero : Script
/// {
///     public override void OnUpdate(float dt)
///     {
///         var animator = Self.GetScript&lt;Animator&gt;();
///         animator.Play(Game.IsKeyDown(Keys.W) ? "Run" : "Idle");   // does nothing if it is already playing
///     }
/// }
/// </code>
/// </example>
public class Animator : Script
{
    private sealed class State
    {
        public AnimationClip Clip = null!;
        public float Time;
        public bool Loop;
        public bool Finished;
    }

    /// <summary>The clip played when the scene starts (empty: the model's first one).</summary>
    public string Clip = "";

    /// <summary>Playback speed: 1 normal, 2 twice as fast, negative plays backwards.</summary>
    public float Speed = 1f;

    /// <summary>Whether the first clip repeats.</summary>
    public bool Loop = true;

    /// <summary>Starts <see cref="Clip"/> as soon as the scene starts.</summary>
    public bool PlayOnStart = true;

    /// <summary>How long switching to another clip blends the two (seconds). 0 cuts straight to it.</summary>
    public float FadeTime = 0.2f;

    /// <summary>Freezes the pose.</summary>
    public bool Paused;

    /// <summary>
    /// The animation moves the object: the steps and turns its root bone makes along the ground are taken out of the pose
    /// and given to the object, so a walk really walks and its feet do not slide. Up and down stays in the pose. An object
    /// with a <see cref="Rigidbody"/> is given the speed instead; to move it yourself, listen to <see cref="RootMoved"/>.
    /// </summary>
    public bool RootMotion;

    /// <summary>The bone whose movement is the object's (empty: the topmost one the animations move, usually the root or the hips).</summary>
    public string RootBone = "";

    /// <summary>
    /// The blend shapes held at a weight, as text: <c>Smile=0.8; Blink=1</c>. The Inspector shows a slider for each shape
    /// instead; scripts use <see cref="SetBlendShape"/>.
    /// </summary>
    public string Shapes
    {
        get => HasShapes
            ? string.Join("; ", Self.Pose!.HeldShapes.Select(s => FormattableString.Invariant($"{s.Key}={s.Value}")))
            : _shapes;
        set
        {
            _shapes = value ?? "";
            if (HasShapes) Self.Pose!.ClearBlendShapes();
            HoldShapes();
        }
    }

    private string _shapes = "";
    private bool HasShapes => Self != null && Self.Model.BlendShapes.Count > 0 && Self.Pose != null;

    /// <summary>Passes on the shapes set before the Animator was on an object.</summary>
    internal void HoldShapes()
    {
        if (_shapes.Length == 0 || !HasShapes) return;
        foreach (var entry in _shapes.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = entry.LastIndexOf('=');
            if (equals > 0 && float.TryParse(entry[(equals + 1)..], System.Globalization.CultureInfo.InvariantCulture, out float weight))
                Self.Pose!.SetBlendShape(entry[..equals].Trim(), weight);
        }
    }

    /// <summary>The names of the model's blend shapes (a smile, a blink...).</summary>
    public IReadOnlyList<string> BlendShapes => Self.Model.BlendShapes;

    /// <summary>
    /// Shows <paramref name="weight"/> of a blend shape, from 0 (none) to 1 (all of it), over whatever the animation does
    /// with it: <c>animator.SetBlendShape("Smile", 0.8f)</c>. It stays until <see cref="ClearBlendShape"/>. Returns false if
    /// the model has no such shape.
    /// </summary>
    public bool SetBlendShape(string name, float weight) => HasShapes && Self.Pose!.SetBlendShape(name, weight);

    /// <summary>Gives a blend shape back to the animation.</summary>
    public void ClearBlendShape(string name)
    {
        if (HasShapes) Self.Pose!.ClearBlendShape(name);
    }

    /// <summary>How much of a blend shape shows now, set by you or by the animation.</summary>
    public float GetBlendShape(string name) => HasShapes ? Self.Pose!.BlendShapeWeight(name) : 0f;

    private State? _current, _previous;
    private int _rootNode = -1;
    private string? _rootFor;       // the RootBone that _rootNode was looked up for
    private Model? _rootModel;
    private bool _pushing;          // the Rigidbody still has the speed given to it
    private float _fade = 1f, _fadeLength;
    private readonly List<(string clip, float time, Action action)> _events = new();
    private Vector3[] _positionA = Array.Empty<Vector3>(), _positionB = Array.Empty<Vector3>();
    private Vector3[] _scaleA = Array.Empty<Vector3>(), _scaleB = Array.Empty<Vector3>();
    private Quaternion[] _rotationA = Array.Empty<Quaternion>(), _rotationB = Array.Empty<Quaternion>();
    private bool[] _touched = Array.Empty<bool>();
    private readonly List<int> _touchedList = new();

    /// <summary>Called when a clip that does not loop reaches its end (with the clip's name).</summary>
    public event Action<string>? ClipFinished;

    /// <summary>
    /// With <see cref="RootMotion"/>, called every frame the animation moves the object: the movement in the world and the
    /// turn about the object's vertical axis in degrees. While anything listens the Animator leaves the object where it is,
    /// so the listener can move it its own way: <c>animator.RootMoved += (move, turn) =&gt; Self.MoveAndSlide(move, 0.5f);</c>
    /// </summary>
    public event Action<Vector3, float>? RootMoved;

    /// <summary>How far <see cref="RootMotion"/> moved the object in the last frame (world space).</summary>
    [NotAParameter]
    public Vector3 RootMotionDelta { get; private set; }

    /// <summary>How far <see cref="RootMotion"/> turned the object in the last frame (degrees, about its vertical axis).</summary>
    [NotAParameter]
    public float RootTurnDelta { get; private set; }

    /// <summary>The names of the model's animations.</summary>
    public IReadOnlyList<string> Clips => Self.Model.Animations.Select(a => a.Name).ToArray();

    /// <summary>The clip playing now (empty if none).</summary>
    public string CurrentClip => _current?.Clip.Name ?? "";

    /// <summary>True while a clip is playing (not paused, and not a finished clip that does not loop).</summary>
    public bool IsPlaying => _current is { Finished: false } && !Paused;

    /// <summary>Seconds into the current clip.</summary>
    public float Time => _current?.Time ?? 0f;

    /// <summary>Where the current clip is, from 0 (start) to 1 (end).</summary>
    public float NormalizedTime => _current == null || _current.Clip.Duration <= 0f ? 0f : _current.Time / _current.Clip.Duration;

    private SkeletonPose? Pose => Self.Pose;

    public override void OnStart()
    {
        if (Pose == null)
        {
            Log.Warn($"Animator on '{Self.Name}': the model has no bones or animations.");
            return;
        }
        if (PlayOnStart && Self.Model.Animations.Count > 0)
            Play(Clip.Length > 0 ? Clip : Self.Model.Animations[0].Name, 0f, Loop);
    }

    /// <summary>
    /// Plays the clip called <paramref name="clip"/> (case does not matter), cross-fading from the one playing over
    /// <paramref name="fade"/> seconds (default: <see cref="FadeTime"/>). Asking for the clip that already plays does
    /// nothing. Returns false if the model has no such clip.
    /// </summary>
    /// <example>
    /// <code>
    /// var animator = Self.GetScript&lt;Animator&gt;();
    /// animator.Play("Run", fade: 0.2f);       // blends into the run
    /// animator.Play("Jump", loop: false);     // plays once
    /// </code>
    /// </example>
    public bool Play(string clip, float fade = -1f, bool loop = true)
    {
        var found = Self.Model.Animations.FirstOrDefault(a => string.Equals(a.Name, clip, StringComparison.OrdinalIgnoreCase));
        if (found == null || Pose == null) return false;
        if (_current != null && _current.Clip == found && !_current.Finished) { _current.Loop = loop; return true; }

        _fadeLength = fade < 0f ? FadeTime : fade;
        _previous = _current != null && _fadeLength > 0f ? _current : null;
        _fade = _previous == null ? 1f : 0f;
        _current = new State { Clip = found, Loop = loop, Time = Speed < 0f ? found.Duration : 0f };
        Paused = false;
        Evaluate();
        return true;
    }

    /// <summary>Stops playing and returns to the pose the model was made in.</summary>
    public void Stop()
    {
        _current = _previous = null;
        Pose?.Reset();
        Pose?.Update();
    }

    /// <summary>Jumps to a moment of the current clip (seconds).</summary>
    public void Seek(float seconds)
    {
        if (_current == null) return;
        _current.Time = Math.Clamp(seconds, 0f, _current.Clip.Duration);
        _current.Finished = false;
        Evaluate();
    }

    /// <summary>Runs <paramref name="action"/> whenever <paramref name="clip"/> passes <paramref name="seconds"/> (a footstep, a swing that hits).</summary>
    public void AddEvent(string clip, float seconds, Action action) => _events.Add((clip, seconds, action));

    /// <summary>Where a bone is in the world (to hang a weapon on a hand: <c>weapon.Position = pos</c>). False if there is no such bone.</summary>
    public bool TryGetBonePosition(string bone, out Vector3 position)
    {
        position = Vector3.Zero;
        if (Pose is not { } pose) return false;
        int node = pose.Skeleton.IndexOf(bone);
        if (node < 0) return false;
        position = Vector3.TransformPosition(Vector3.Zero, pose.NodeMatrix(node) * Self.Transform.WorldMatrix);
        return true;
    }

    public override void OnUpdate(float deltaTime)
    {
        RootMotionDelta = Vector3.Zero;
        RootTurnDelta = 0f;
        if (deltaTime <= 0f) return;
        if (Pose == null || _current == null || Paused) { MoveObject(default, deltaTime); return; }

        var playing = _current;
        var motion = Advance(playing, deltaTime, fireEvents: true);
        if (_previous != null)
        {
            var fading = Advance(_previous, deltaTime, fireEvents: false);
            _fade += deltaTime / MathF.Max(_fadeLength, 1e-4f);
            if (_fade >= 1f) { _previous = null; _fade = 1f; }
            // An event may just have started another clip: this frame's steps were still all the old one's
            if (_current == playing) motion = GroundMotion.Blend(fading, motion, FadeWeight);
        }
        Evaluate();
        MoveObject(motion, deltaTime);
    }

    // ---- root motion -----------------------------------------------------------------------------

    /// <summary>A movement along the ground in the model's space: a turn about Y (radians), then a step.</summary>
    private readonly record struct GroundMotion(float Turn, Vector3 Step)
    {
        /// <summary>This movement, then <paramref name="next"/>.</summary>
        public GroundMotion Then(GroundMotion next) => new(Wrap(Turn + next.Turn), Rotate(Step, next.Turn) + next.Step);

        public GroundMotion Inverse() => new(-Turn, -Rotate(Step, -Turn));

        public Matrix4 Matrix => Matrix4.CreateRotationY(Turn) * Matrix4.CreateTranslation(Step);

        public static GroundMotion Blend(GroundMotion from, GroundMotion to, float weight) =>
            new(from.Turn + Wrap(to.Turn - from.Turn) * weight, Vector3.Lerp(from.Step, to.Step, weight));

        public static Vector3 Rotate(Vector3 v, float turn) => Vector3.TransformVector(v, Matrix4.CreateRotationY(turn));

        public static float Wrap(float angle) => MathF.IEEERemainder(angle, MathF.Tau);
    }

    /// <summary>The node that carries the object, or -1 (root motion is off, or nothing in the model moves).</summary>
    private int RootNode()
    {
        if (!RootMotion || Pose is not { } pose) return -1;
        if (_rootFor == RootBone && _rootModel == Self.Model) return _rootNode;
        _rootFor = RootBone;
        _rootModel = Self.Model;
        if (RootBone.Length > 0)
        {
            _rootNode = pose.Skeleton.IndexOf(RootBone);
            if (_rootNode < 0) Log.Warn($"Animator on '{Self.Name}': the model has no bone called '{RootBone}', so there is no root motion.");
            return _rootNode;
        }

        // Parents come before their children: the first node that goes anywhere is the topmost one
        _rootNode = -1;
        foreach (var clip in Self.Model.Animations)
            foreach (var track in clip.Tracks)
                if ((_rootNode < 0 || track.Node < _rootNode) && track.Positions.Any(p => (p - track.Positions[0]).LengthSquared > 1e-10f))
                    _rootNode = track.Node;
        return _rootNode;
    }

    /// <summary>The root node's matrix in the model's space at a moment of a clip (what it hangs on is taken as modelled).</summary>
    private static Matrix4 RootMatrix(SkeletonPose pose, NodeTrack track, float time)
    {
        var skeleton = pose.Skeleton;
        int node = track.Node, parent = skeleton.Parents[node];
        var local = Skeleton.Compose(track.SamplePosition(time, skeleton.BindPosition[node]),
            track.SampleRotation(time, skeleton.BindRotation[node]), track.SampleScale(time, skeleton.BindScale[node]));
        return parent < 0 ? local : local * pose.BindGlobal(parent);
    }

    /// <summary>How far a clip has carried its root along the ground since its first frame.</summary>
    private GroundMotion Travelled(AnimationClip clip, float time)
    {
        int node = RootNode();
        if (node < 0 || Array.Find(clip.Tracks, t => t.Node == node) is not { } track) return default;
        var first = RootMatrix(Pose!, track, 0f);
        var now = RootMatrix(Pose!, track, time);

        // Of the turn since the first frame, the part about the vertical
        var turned = Matrix3.Transpose(new Matrix3(Matrix4.CreateFromQuaternion(first.ExtractRotation()))) *
                     new Matrix3(Matrix4.CreateFromQuaternion(now.ExtractRotation()));
        var q = new Matrix4(turned).ExtractRotation();
        float turn = MathF.Abs(q.Y) + MathF.Abs(q.W) < 1e-6f ? 0f : GroundMotion.Wrap(2f * MathF.Atan2(q.Y, q.W));
        var step = now.ExtractTranslation() - GroundMotion.Rotate(first.ExtractTranslation(), turn);
        step.Y = 0f;
        return new GroundMotion(turn, step);
    }

    /// <summary>The movement between two moments of a clip that went past its end (or, backwards, its start) <paramref name="loops"/> times.</summary>
    private GroundMotion Moved(AnimationClip clip, float before, float after, int loops)
    {
        if (RootNode() < 0) return default;
        // Where the object is after the movement M(t) of the clip is M(t) in front of its place: the later one goes first
        var motion = Travelled(clip, after);
        if (loops != 0)
        {
            var whole = Travelled(clip, clip.Duration);
            if (loops < 0) whole = whole.Inverse();
            for (int i = 0; i < Math.Min(Math.Abs(loops), 1000); i++) motion = motion.Then(whole);
        }
        return motion.Then(Travelled(clip, before).Inverse());
    }

    private void MoveObject(GroundMotion motion, float deltaTime)
    {
        var body = Self.GetScript<Rigidbody>();
        bool pushes = body is { IsSimulated: true, IsKinematic: false, IsTrigger: false } && RootMoved == null;
        if (motion == default)
        {
            // Let go of the body once; after that whatever else moves it is free to
            if (_pushing && pushes) Push(body!, Vector3.Zero, 0f);
            _pushing = false;
            return;
        }

        var transform = Self.Transform;
        RootMotionDelta = Vector3.TransformVector(motion.Step, transform.WorldMatrix);
        RootTurnDelta = motion.Turn * MathUtil.Rad2Deg;
        if (RootMoved != null)
        {
            _pushing = false;
            RootMoved(RootMotionDelta, RootTurnDelta);
        }
        else if (pushes)
        {
            Push(body!, RootMotionDelta / deltaTime, motion.Turn / deltaTime);
            _pushing = true;
        }
        else
        {
            transform.Position += Vector3.TransformVector(motion.Step, transform.LocalMatrix);
            if (motion.Turn != 0f)
                transform.Rotation = (Matrix4.CreateRotationY(motion.Turn) * Matrix4.CreateFromQuaternion(transform.Rotation)).ExtractRotation();
        }
    }

    private void Push(Rigidbody body, Vector3 velocity, float spin)
    {
        body.Velocity = new Vector3(velocity.X, body.Velocity.Y, velocity.Z);   // falling is gravity's business
        body.AngularVelocity = Vector3.Normalize(Vector3.TransformVector(Vector3.UnitY, Self.Transform.WorldMatrix)) * spin;
    }

    /// <summary>Moves a clip on; returns how far it carried its root meanwhile.</summary>
    private GroundMotion Advance(State state, float deltaTime, bool fireEvents)
    {
        if (state.Finished) return default;
        float duration = state.Clip.Duration;
        float before = state.Time;
        float after = before + deltaTime * Speed;

        if (duration <= 0f) { state.Time = 0f; return default; }
        bool wrapped = false, finished = false;
        int loops = 0;
        if (state.Loop)
        {
            if (after >= duration) { loops = (int)(after / duration); after %= duration; wrapped = true; }
            else if (after < 0f) { loops = (int)(after / duration) - 1; after = duration + after % duration; wrapped = true; }
        }
        else if (after >= duration) { after = duration; finished = true; }
        else if (after <= 0f && Speed < 0f) { after = 0f; finished = true; }
        state.Time = after;
        var motion = Moved(state.Clip, before, after, loops);

        if (fireEvents)
            foreach (var (clip, at, action) in _events.ToArray())
            {
                if (!string.Equals(clip, state.Clip.Name, StringComparison.OrdinalIgnoreCase)) continue;
                bool passed = Speed >= 0f
                    ? (wrapped ? at > before || at <= after : at > before && at <= after)
                    : (wrapped ? at < before || at >= after : at < before && at >= after);
                if (passed) action();
            }

        if (finished)
        {
            state.Finished = true;
            if (fireEvents) ClipFinished?.Invoke(state.Clip.Name);
        }
        return motion;
    }

    /// <summary>Samples the playing clip (and the one fading out) into the pose.</summary>
    private void Evaluate()
    {
        var pose = Pose;
        if (pose == null || _current == null) return;
        var skeleton = pose.Skeleton;
        if (_touched.Length != skeleton.Count)
        {
            int n = skeleton.Count;
            _positionA = new Vector3[n]; _positionB = new Vector3[n];
            _scaleA = new Vector3[n]; _scaleB = new Vector3[n];
            _rotationA = new Quaternion[n]; _rotationB = new Quaternion[n];
            _touched = new bool[n];
        }

        pose.Reset();
        _touchedList.Clear();
        Touch(_current);
        if (_previous != null) Touch(_previous);
        foreach (int n in _touchedList)   // a node only one of the two clips moves is blended with its rest values on the other side
        {
            _positionA[n] = _positionB[n] = skeleton.BindPosition[n];
            _rotationA[n] = _rotationB[n] = skeleton.BindRotation[n];
            _scaleA[n] = _scaleB[n] = skeleton.BindScale[n];
        }
        Overlay(_current, _positionA, _rotationA, _scaleA);
        if (_previous != null) Overlay(_previous, _positionB, _rotationB, _scaleB);

        int root = RootNode();
        if (root >= 0)
        {
            KeepInPlace(pose, _current, root, _positionA, _rotationA, _scaleA);
            if (_previous != null) KeepInPlace(pose, _previous, root, _positionB, _rotationB, _scaleB);
        }

        float w = FadeWeight;
        foreach (int node in _touchedList)
        {
            if (_previous == null)
                pose.SetLocal(node, _positionA[node], _rotationA[node], _scaleA[node]);
            else
                pose.SetLocal(node, Vector3.Lerp(_positionB[node], _positionA[node], w),
                    Quaternion.Slerp(_rotationB[node], _rotationA[node], w), Vector3.Lerp(_scaleB[node], _scaleA[node], w));
        }
        foreach (int node in _touchedList) _touched[node] = false;
        pose.AnimateShapes(_current.Clip, _current.Time, w);
        if (_previous != null) pose.AnimateShapes(_previous.Clip, _previous.Time, 1f - w);
        pose.Update();
    }

    /// <summary>How much of the pose is the current clip's (the rest is the one fading out): eases in and out.</summary>
    private float FadeWeight => _previous == null ? 1f : _fade * _fade * (3f - 2f * _fade);

    /// <summary>Takes out of the root's pose what the clip has carried it along the ground: the object does that part.</summary>
    private void KeepInPlace(SkeletonPose pose, State state, int root, Vector3[] positions, Quaternion[] rotations, Vector3[] scales)
    {
        var travelled = Travelled(state.Clip, state.Time);
        if (travelled == default) return;
        var local = Skeleton.Compose(positions[root], rotations[root], scales[root]);
        int parent = pose.Skeleton.Parents[root];
        var above = parent < 0 ? Matrix4.Identity : pose.BindGlobal(parent);
        if (MathF.Abs(above.Determinant) < 1e-20f) return;
        Skeleton.Decompose(local * above * travelled.Inverse().Matrix * Matrix4.Invert(above), out positions[root], out rotations[root], out _);
    }

    private void Touch(State state)
    {
        foreach (var track in state.Clip.Tracks)
            if (!_touched[track.Node]) { _touched[track.Node] = true; _touchedList.Add(track.Node); }
    }

    /// <summary>The clip's values at its time for every node it moves.</summary>
    private static void Overlay(State state, Vector3[] positions, Quaternion[] rotations, Vector3[] scales)
    {
        foreach (var track in state.Clip.Tracks)
        {
            int n = track.Node;
            positions[n] = track.SamplePosition(state.Time, positions[n]);
            rotations[n] = track.SampleRotation(state.Time, rotations[n]);
            scales[n] = track.SampleScale(state.Time, scales[n]);
        }
    }
}
