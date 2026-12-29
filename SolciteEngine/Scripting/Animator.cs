using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Utils;

namespace SolciteEngine.Scripting;

/// <summary>
/// Plays the animations of a skinned model (an FBX, glTF or DAE with bones) on its object: walk, run, idle... Switching
/// from one to another cross-fades them, <see cref="Blend"/> mixes two (between a walk and a run) and
/// <see cref="PlayLayer"/> plays one on part of the body (attack while walking). The clips come with the model file;
/// <see cref="Clips"/> lists their names. The skinning itself runs on the GPU.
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
        public AnimationClip? Other;          // the second clip of a Blend, kept at the same point of its cycle
        public float Amount, TargetAmount;    // how much of Other shows, and where it is going

        /// <summary>The clip that shows the most.</summary>
        public AnimationClip Main => Other != null && Amount >= 0.5f ? Other : Clip;
        public float Phase => Clip.Duration <= 0f ? 0f : Time / Clip.Duration;
    }

    /// <summary>A clip played on one bone and everything under it, over the rest.</summary>
    private sealed class Layer
    {
        public State State = null!;
        public int Bone;
        public bool[] Mask = null!;
        public float FadeLength;
        public float In, Out = 1f;            // how far it has faded in, and how much is left once it is stopped
        public bool Stopping, Replaced;

        public float Weight(float speed)
        {
            float w = MathF.Min(In, Out);
            // A clip that plays once gives the body back while it shows its last moments
            if (!State.Loop && FadeLength > 0f && speed != 0f)
            {
                float left = speed > 0f ? State.Clip.Duration - State.Time : State.Time;
                w = MathF.Min(w, left / (FadeLength * MathF.Abs(speed)));
            }
            w = Math.Clamp(w, 0f, 1f);
            return w * w * (3f - 2f * w);
        }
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
    private float _blendLength;     // how long Blend takes to go from one end to the other
    private readonly List<Layer> _layers = new();
    private readonly List<(string clip, float time, Action action)> _events = new();
    private Vector3[] _positionA = Array.Empty<Vector3>(), _positionB = Array.Empty<Vector3>();
    private Vector3[] _scaleA = Array.Empty<Vector3>(), _scaleB = Array.Empty<Vector3>();
    private Quaternion[] _rotationA = Array.Empty<Quaternion>(), _rotationB = Array.Empty<Quaternion>();
    private Vector3[] _positionC = Array.Empty<Vector3>(), _scaleC = Array.Empty<Vector3>();
    private Quaternion[] _rotationC = Array.Empty<Quaternion>();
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

    /// <summary>The clip playing now (empty if none). During a <see cref="Blend"/>, the one that shows the most.</summary>
    public string CurrentClip => _current?.Main.Name ?? "";

    /// <summary>The last clip started with <see cref="PlayLayer"/> that is still playing (empty if none).</summary>
    public string LayerClip => _layers.LastOrDefault(l => !l.Stopping && !l.State.Finished)?.State.Clip.Name ?? "";

    /// <summary>True while a clip is playing (not paused, and not a finished clip that does not loop).</summary>
    public bool IsPlaying => _current is { Finished: false } && !Paused;

    /// <summary>Seconds into the current clip.</summary>
    public float Time => _current == null ? 0f : _current.Phase * _current.Main.Duration;

    /// <summary>Where the current clip is, from 0 (start) to 1 (end).</summary>
    public float NormalizedTime => _current?.Phase ?? 0f;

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
        var found = Find(clip);
        if (found == null || Pose == null) return false;
        if (_current != null && _current.Other == null && _current.Clip == found && !_current.Finished) { _current.Loop = loop; return true; }

        SwitchTo(new State { Clip = found, Loop = loop, Time = Speed < 0f ? found.Duration : 0f }, fade);
        return true;
    }

    /// <summary>
    /// Mixes two looping clips, from all <paramref name="first"/> (<paramref name="amount"/> 0) to all
    /// <paramref name="second"/> (1): between a walk and a run for instance. Both stay at the same point of their cycle, so
    /// the feet keep in step, and a change of <paramref name="amount"/> is eased over <paramref name="fade"/> seconds
    /// (default: <see cref="FadeTime"/>). Call it every frame with the amount wanted. Returns false if the model lacks one
    /// of the clips.
    /// </summary>
    /// <example>
    /// <code>
    /// var animator = Self.GetScript&lt;Animator&gt;();
    /// animator.Blend("Walk", "Run", Game.IsKeyDown(Keys.LeftShift) ? 1f : 0f, fade: 0.4f);
    /// </code>
    /// </example>
    public bool Blend(string first, string second, float amount, float fade = -1f)
    {
        var a = Find(first);
        var b = Find(second);
        if (a == null || b == null || Pose == null) return false;
        amount = Math.Clamp(amount, 0f, 1f);
        if (a == b || a.Duration <= 0f || b.Duration <= 0f) return Play(amount < 0.5f ? first : second, fade);

        _blendLength = fade < 0f ? FadeTime : fade;
        if (_current != null && _current.Clip == a && _current.Other == b) _current.TargetAmount = amount;
        else if (_current is { Other: null } && (_current.Clip == a || _current.Clip == b))
        {
            // One of the two already plays: the other joins it where it is in its cycle
            float start = _current.Clip == a ? 0f : 1f;
            _current = new State { Clip = a, Other = b, Loop = true, Time = _current.Phase * a.Duration, Amount = start, TargetAmount = amount };
            Paused = false;
        }
        else SwitchTo(new State { Clip = a, Other = b, Loop = true, Amount = amount, TargetAmount = amount }, fade);
        return true;
    }

    /// <summary>
    /// Plays <paramref name="clip"/> on <paramref name="bone"/> and everything under it, over what the rest of the body
    /// does: an attack, a reload or a wave from the spine up while the legs keep walking. It fades in and, when it does not
    /// loop, out again at its end. Another clip on the same bone takes its place. Asking for the one already playing does
    /// nothing. Returns false if the model has no such clip or bone.
    /// </summary>
    /// <example>
    /// <code>
    /// var animator = Self.GetScript&lt;Animator&gt;();
    /// animator.Play("Walk");
    /// if (Game.IsKeyDown(Keys.Space)) animator.PlayLayer("Attack", "Spine");
    /// </code>
    /// </example>
    public bool PlayLayer(string clip, string bone, bool loop = false, float fade = -1f)
    {
        var found = Find(clip);
        if (found == null || Pose is not { } pose) return false;
        var skeleton = pose.Skeleton;
        int node = skeleton.IndexOf(bone);
        if (node < 0)
        {
            Log.Warn($"Animator on '{Self.Name}': the model has no bone called '{bone}'.");
            return false;
        }
        if (_layers.Any(l => l.Bone == node && l.State.Clip == found && !l.State.Finished && !l.Stopping && !l.Replaced)) return true;

        var mask = new bool[skeleton.Count];
        for (int i = node; i < mask.Length; i++) mask[i] = i == node || (skeleton.Parents[i] >= 0 && mask[skeleton.Parents[i]]);
        float length = fade < 0f ? FadeTime : fade;
        foreach (var other in _layers.Where(l => l.Bone == node)) other.Replaced = true;
        if (length <= 0f) _layers.RemoveAll(l => l.Bone == node);
        _layers.Add(new Layer
        {
            State = new State { Clip = found, Loop = loop, Time = Speed < 0f ? found.Duration : 0f },
            Bone = node, Mask = mask, FadeLength = length, In = length <= 0f ? 1f : 0f,
        });
        Paused = false;
        Evaluate();
        return true;
    }

    /// <summary>
    /// Fades out what <see cref="PlayLayer"/> plays on <paramref name="bone"/> (empty: on every bone) over
    /// <paramref name="fade"/> seconds (default: the fade it started with).
    /// </summary>
    public void StopLayer(string bone = "", float fade = -1f)
    {
        if (Pose is not { } pose) return;
        int node = bone.Length == 0 ? -1 : pose.Skeleton.IndexOf(bone);
        if (bone.Length > 0 && node < 0) return;
        foreach (var layer in _layers.ToArray())
        {
            if (node >= 0 && layer.Bone != node) continue;
            if (fade >= 0f) layer.FadeLength = fade;
            if (!layer.Stopping) layer.Out = MathF.Min(layer.In, 1f);
            layer.Stopping = true;
            if (layer.FadeLength <= 0f) _layers.Remove(layer);
        }
        Evaluate();
    }

    private AnimationClip? Find(string clip) =>
        Self.Model.Animations.FirstOrDefault(a => string.Equals(a.Name, clip, StringComparison.OrdinalIgnoreCase));

    private void SwitchTo(State next, float fade)
    {
        _fadeLength = fade < 0f ? FadeTime : fade;
        _previous = _current != null && _fadeLength > 0f ? _current : null;
        _fade = _previous == null ? 1f : 0f;
        _current = next;
        Paused = false;
        Evaluate();
    }

    /// <summary>Stops playing and returns to the pose the model was made in.</summary>
    public void Stop()
    {
        _current = _previous = null;
        _layers.Clear();
        Pose?.Reset();
        Pose?.Update();
    }

    /// <summary>Jumps to a moment of the current clip (seconds).</summary>
    public void Seek(float seconds)
    {
        if (_current == null) return;
        float duration = _current.Main.Duration;
        _current.Time = duration <= 0f ? 0f : Math.Clamp(seconds, 0f, duration) / duration * _current.Clip.Duration;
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
        if (Pose == null || (_current == null && _layers.Count == 0) || Paused) { MoveObject(default, deltaTime); return; }

        var playing = _current;
        var motion = playing == null ? default : Advance(playing, deltaTime, fireEvents: true);
        if (_previous != null)
        {
            var fading = Advance(_previous, deltaTime, fireEvents: false);
            _fade += deltaTime / MathF.Max(_fadeLength, 1e-4f);
            if (_fade >= 1f) { _previous = null; _fade = 1f; }
            // An event may just have started another clip: this frame's steps were still all the old one's
            if (_current == playing) motion = GroundMotion.Blend(fading, motion, FadeWeight);
        }
        AdvanceLayers(deltaTime);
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

    private void AdvanceLayers(float deltaTime)
    {
        if (_layers.Count == 0) return;
        foreach (var layer in _layers.ToArray())   // an event may start or stop layers
        {
            if (!_layers.Contains(layer)) continue;
            Advance(layer.State, deltaTime, fireEvents: !layer.Stopping && !layer.Replaced);
            float step = deltaTime / MathF.Max(layer.FadeLength, 1e-4f);
            layer.In = MathF.Min(layer.In + step, 1f);
            if (layer.Stopping) layer.Out -= step;
        }
        foreach (var top in _layers.ToArray())
        {
            if (top.Replaced || top.Stopping) continue;
            // One that has fully taken the place of another on the same bone lets it go
            if (top.In >= 1f) _layers.RemoveAll(l => l.Replaced && l.Bone == top.Bone);
            // One that ended before that: what it was replacing leaves too
            else if (top.State is { Loop: false, Finished: true })
                foreach (var old in _layers.Where(l => l.Replaced && !l.Stopping && l.Bone == top.Bone))
                {
                    old.Out = old.In;
                    old.Stopping = true;
                }
        }
        _layers.RemoveAll(l => (l.Stopping && l.Out <= 1e-4f) || (!l.State.Loop && l.State.Finished));
    }

    /// <summary>Moves a clip on; returns how far it carried its root meanwhile.</summary>
    private GroundMotion Advance(State state, float deltaTime, bool fireEvents)
    {
        if (state.Finished) return default;
        if (state.Other != null)
        {
            float step = _blendLength <= 0f ? 1f : deltaTime / _blendLength;
            state.Amount += Math.Clamp(state.TargetAmount - state.Amount, -step, step);
        }
        // A blend goes round in a time between those of its two clips
        float duration = state.Other == null ? state.Clip.Duration : MathHelper.Lerp(state.Clip.Duration, state.Other.Duration, state.Amount);
        float before = state.Phase * duration;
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
        float from = duration > 0f ? before / duration : 0f, to = after / duration;
        state.Time = to * state.Clip.Duration;
        var motion = Moved(state.Clip, from * state.Clip.Duration, state.Time, loops);
        if (state.Other is { } other)
            motion = GroundMotion.Blend(motion, Moved(other, from * other.Duration, to * other.Duration, loops), state.Amount);
        // Events are those of the clip that shows the most, at its own seconds
        var main = state.Main;
        before = from * main.Duration;
        after = to * main.Duration;

        if (fireEvents)
            foreach (var (clip, at, action) in _events.ToArray())
            {
                if (!string.Equals(clip, main.Name, StringComparison.OrdinalIgnoreCase)) continue;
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

    /// <summary>Samples the playing clip (and the one fading out), then the layers over them, into the pose.</summary>
    private void Evaluate()
    {
        var pose = Pose;
        if (pose == null) return;
        var skeleton = pose.Skeleton;
        if (_touched.Length != skeleton.Count)
        {
            int n = skeleton.Count;
            _positionA = new Vector3[n]; _positionB = new Vector3[n]; _positionC = new Vector3[n];
            _scaleA = new Vector3[n]; _scaleB = new Vector3[n]; _scaleC = new Vector3[n];
            _rotationA = new Quaternion[n]; _rotationB = new Quaternion[n]; _rotationC = new Quaternion[n];
            _touched = new bool[n];
        }

        pose.Reset();
        _touchedList.Clear();
        if (_current != null) Touch(_current);
        if (_previous != null) Touch(_previous);
        foreach (var layer in _layers) Touch(layer.State.Clip, layer.Mask);
        foreach (int n in _touchedList)   // a node only one of the clips moves is blended with its rest values on the other side
        {
            _positionA[n] = _positionB[n] = skeleton.BindPosition[n];
            _rotationA[n] = _rotationB[n] = skeleton.BindRotation[n];
            _scaleA[n] = _scaleB[n] = skeleton.BindScale[n];
        }
        int root = RootNode();
        if (_current != null) Sample(pose, _current, root, _positionA, _rotationA, _scaleA);
        if (_previous != null) Sample(pose, _previous, root, _positionB, _rotationB, _scaleB);

        float w = FadeWeight;
        if (_previous != null)
            foreach (int node in _touchedList) Mix(node, _positionB, _rotationB, _scaleB, 1f - w);
        foreach (var layer in _layers) Apply(pose, layer, root);

        foreach (int node in _touchedList)
        {
            pose.SetLocal(node, _positionA[node], _rotationA[node], _scaleA[node]);
            _touched[node] = false;
        }
        if (_current != null) AnimateShapes(pose, _current, w);
        if (_previous != null) AnimateShapes(pose, _previous, 1f - w);
        foreach (var layer in _layers) AnimateShapes(pose, layer.State, layer.Weight(Speed));
        pose.Update();
    }

    /// <summary>A clip's pose (or a blend's), with what carries the object taken out.</summary>
    private void Sample(SkeletonPose pose, State state, int root, Vector3[] positions, Quaternion[] rotations, Vector3[] scales)
    {
        Overlay(state.Clip, state.Time, positions, rotations, scales);
        if (root >= 0) KeepInPlace(pose, state.Clip, state.Time, root, positions, rotations, scales);
        if (state.Other is not { } other) return;

        var skeleton = pose.Skeleton;
        foreach (int n in _touchedList)
        {
            _positionC[n] = skeleton.BindPosition[n];
            _rotationC[n] = skeleton.BindRotation[n];
            _scaleC[n] = skeleton.BindScale[n];
        }
        float time = state.Phase * other.Duration;
        Overlay(other, time, _positionC, _rotationC, _scaleC);
        if (root >= 0) KeepInPlace(pose, other, time, root, _positionC, _rotationC, _scaleC);
        foreach (int n in _touchedList)
        {
            positions[n] = Vector3.Lerp(positions[n], _positionC[n], state.Amount);
            rotations[n] = Quaternion.Slerp(rotations[n], _rotationC[n], state.Amount);
            scales[n] = Vector3.Lerp(scales[n], _scaleC[n], state.Amount);
        }
    }

    /// <summary>Mixes a share of another pose into the one being built (A).</summary>
    private void Mix(int node, Vector3[] positions, Quaternion[] rotations, Vector3[] scales, float share)
    {
        _positionA[node] = Vector3.Lerp(_positionA[node], positions[node], share);
        _rotationA[node] = Quaternion.Slerp(_rotationA[node], rotations[node], share);
        _scaleA[node] = Vector3.Lerp(_scaleA[node], scales[node], share);
    }

    /// <summary>Puts a layer over the pose, on the nodes under its bone that its clip moves.</summary>
    private void Apply(SkeletonPose pose, Layer layer, int root)
    {
        float weight = layer.Weight(Speed);
        if (weight <= 0f) return;
        var clip = layer.State.Clip;
        float time = layer.State.Time;
        foreach (var track in clip.Tracks)
        {
            int n = track.Node;
            if (!layer.Mask[n]) continue;
            _positionC[n] = track.SamplePosition(time, _positionA[n]);
            _rotationC[n] = track.SampleRotation(time, _rotationA[n]);
            _scaleC[n] = track.SampleScale(time, _scaleA[n]);
            if (n == root) KeepInPlace(pose, clip, time, root, _positionC, _rotationC, _scaleC);
            Mix(n, _positionC, _rotationC, _scaleC, weight);
        }
    }

    private static void AnimateShapes(SkeletonPose pose, State state, float share)
    {
        if (state.Other is not { } other)
        {
            pose.AnimateShapes(state.Clip, state.Time, share);
            return;
        }
        pose.AnimateShapes(state.Clip, state.Time, share * (1f - state.Amount));
        pose.AnimateShapes(other, state.Phase * other.Duration, share * state.Amount);
    }

    /// <summary>How much of the pose is the current clip's (the rest is the one fading out): eases in and out.</summary>
    private float FadeWeight => _previous == null ? 1f : _fade * _fade * (3f - 2f * _fade);

    /// <summary>Takes out of the root's pose what the clip has carried it along the ground: the object does that part.</summary>
    private void KeepInPlace(SkeletonPose pose, AnimationClip clip, float time, int root, Vector3[] positions, Quaternion[] rotations, Vector3[] scales)
    {
        var travelled = Travelled(clip, time);
        if (travelled == default) return;
        var local = Skeleton.Compose(positions[root], rotations[root], scales[root]);
        int parent = pose.Skeleton.Parents[root];
        var above = parent < 0 ? Matrix4.Identity : pose.BindGlobal(parent);
        if (MathF.Abs(above.Determinant) < 1e-20f) return;
        Skeleton.Decompose(local * above * travelled.Inverse().Matrix * Matrix4.Invert(above), out positions[root], out rotations[root], out _);
    }

    private void Touch(State state)
    {
        Touch(state.Clip);
        if (state.Other != null) Touch(state.Other);
    }

    private void Touch(AnimationClip clip, bool[]? mask = null)
    {
        foreach (var track in clip.Tracks)
            if ((mask == null || mask[track.Node]) && !_touched[track.Node]) { _touched[track.Node] = true; _touchedList.Add(track.Node); }
    }

    /// <summary>The clip's values at a time for every node it moves.</summary>
    private static void Overlay(AnimationClip clip, float time, Vector3[] positions, Quaternion[] rotations, Vector3[] scales)
    {
        foreach (var track in clip.Tracks)
        {
            int n = track.Node;
            positions[n] = track.SamplePosition(time, positions[n]);
            rotations[n] = track.SampleRotation(time, rotations[n]);
            scales[n] = track.SampleScale(time, scales[n]);
        }
    }
}
