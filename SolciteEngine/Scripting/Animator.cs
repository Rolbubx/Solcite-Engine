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

    private State? _current, _previous;
    private float _fade = 1f, _fadeLength;
    private readonly List<(string clip, float time, Action action)> _events = new();
    private Vector3[] _positionA = Array.Empty<Vector3>(), _positionB = Array.Empty<Vector3>();
    private Vector3[] _scaleA = Array.Empty<Vector3>(), _scaleB = Array.Empty<Vector3>();
    private Quaternion[] _rotationA = Array.Empty<Quaternion>(), _rotationB = Array.Empty<Quaternion>();
    private bool[] _touched = Array.Empty<bool>();
    private readonly List<int> _touchedList = new();

    /// <summary>Called when a clip that does not loop reaches its end (with the clip's name).</summary>
    public event Action<string>? ClipFinished;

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
        if (Pose == null || _current == null || Paused || deltaTime <= 0f) return;

        Advance(_current, deltaTime, fireEvents: true);
        if (_previous != null)
        {
            Advance(_previous, deltaTime, fireEvents: false);
            _fade += deltaTime / MathF.Max(_fadeLength, 1e-4f);
            if (_fade >= 1f) { _previous = null; _fade = 1f; }
        }
        Evaluate();
    }

    private void Advance(State state, float deltaTime, bool fireEvents)
    {
        if (state.Finished) return;
        float duration = state.Clip.Duration;
        float before = state.Time;
        float after = before + deltaTime * Speed;

        if (duration <= 0f) { state.Time = 0f; return; }
        bool wrapped = false, finished = false;
        if (state.Loop)
        {
            if (after >= duration) { after %= duration; wrapped = true; }
            else if (after < 0f) { after = duration + after % duration; wrapped = true; }
        }
        else if (after >= duration) { after = duration; finished = true; }
        else if (after <= 0f && Speed < 0f) { after = 0f; finished = true; }
        state.Time = after;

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

        float w = _previous == null ? 1f : _fade * _fade * (3f - 2f * _fade);   // ease in and out
        foreach (int node in _touchedList)
        {
            if (_previous == null)
                pose.SetLocal(node, _positionA[node], _rotationA[node], _scaleA[node]);
            else
                pose.SetLocal(node, Vector3.Lerp(_positionB[node], _positionA[node], w),
                    Quaternion.Slerp(_rotationB[node], _rotationA[node], w), Vector3.Lerp(_scaleB[node], _scaleA[node], w));
        }
        foreach (int node in _touchedList) _touched[node] = false;
        pose.Update();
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
