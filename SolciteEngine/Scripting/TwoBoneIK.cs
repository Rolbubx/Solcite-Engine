using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Physics;
using SolciteEngine.Utils;

namespace SolciteEngine.Scripting;

/// <summary>
/// Base of the inverse kinematics components: they bend the bones of a skinned model after its <see cref="Animator"/> posed
/// it, each frame from the animation again. Several on one object work in the order they were added.
/// </summary>
public abstract class InverseKinematics : Script
{
    /// <summary>Name of the object to aim at (empty: none, or <see cref="TargetPosition"/>).</summary>
    public string Target = "";

    /// <summary>How much of it is applied: 0 leaves the animation alone, 1 aims exactly.</summary>
    public float Weight = 1f;

    /// <summary>A point in the world to aim at instead of <see cref="Target"/>, for scripts (null: use <see cref="Target"/>).</summary>
    [NotAParameter]
    public Vector3? TargetPosition { get; set; }

    private readonly Dictionary<string, GameObject> _found = new();
    private readonly HashSet<string> _warned = new();

    /// <summary>Where to aim, in the world, or null.</summary>
    private protected Vector3? Aim => TargetPosition ?? Place(Target);

    /// <summary>Where the object called <paramref name="name"/> is, or null (it may appear later).</summary>
    private protected Vector3? Place(string name)
    {
        if (name.Length == 0) return null;
        if (!_found.TryGetValue(name, out var obj) || obj.IsDestroyed || obj.Scene != Self.Scene || obj.Name != name)
        {
            obj = Scene.Find(name);
            if (obj == null)
            {
                _found.Remove(name);
                Warn($"there is no object named '{name}'.");
                return null;
            }
            _found[name] = obj;
        }
        return obj.Transform.WorldPosition;
    }

    /// <summary>The number of a bone, or -1 (said once in the log).</summary>
    private protected int FindBone(SkeletonPose pose, string bone)
    {
        int node = pose.Skeleton.IndexOf(bone);
        if (node < 0) Warn(bone.Length == 0 ? "set the name of the bone." : $"the model has no bone called '{bone}'.");
        return node;
    }

    private protected void Warn(string message)
    {
        if (_warned.Add(message)) Log.Warn($"{GetType().Name} on '{Self.Name}': {message}");
    }

    /// <summary>The smallest turn that takes direction <paramref name="from"/> to <paramref name="to"/> (both of length 1), as an axis times an angle.</summary>
    private protected static Vector3 Arc(Vector3 from, Vector3 to)
    {
        var axis = Vector3.Cross(from, to);
        float sine = axis.Length, cosine = Vector3.Dot(from, to);
        if (sine > 1e-6f) return axis * (MathF.Atan2(sine, cosine) / sine);
        return cosine > 0f ? Vector3.Zero : Side(from) * MathF.PI;   // straight back: any way round will do
    }

    private protected static Matrix3 Turn(Vector3 arc)
    {
        float angle = arc.Length;
        return angle < 1e-7f ? Matrix3.Identity : Matrix3.CreateFromAxisAngle(arc / angle, angle);
    }

    /// <summary>Some direction square to <paramref name="direction"/>.</summary>
    private protected static Vector3 Side(Vector3 direction) =>
        Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));

    /// <summary>The part of <paramref name="v"/> square to <paramref name="axis"/>, of length 1; null if there is none.</summary>
    private protected static Vector3? Across(Vector3 v, Vector3 axis)
    {
        float length = v.Length;
        v -= axis * Vector3.Dot(v, axis);
        return v.Length <= 1e-4f * length || length < 1e-12f ? null : v.Normalized();
    }
}

/// <summary>
/// Bends an arm or a leg so that its end reaches a point: a hand on a door handle, two hands on a rifle, or feet that stand
/// on stairs and slopes (<see cref="PlantOnGround"/>). It works on top of the <see cref="Animator"/>, or without one.
/// </summary>
/// <example>
/// <code>
/// // The right hand takes hold of the object called "Handle"
/// Self.AddScript(new TwoBoneIK { Bone = "RightHand", Target = "Handle" });
///
/// // Feet that follow the ground
/// Self.AddScript(new TwoBoneIK { Bone = "LeftFoot", PlantOnGround = true });
/// Self.AddScript(new TwoBoneIK { Bone = "RightFoot", PlantOnGround = true });
/// </code>
/// </example>
public class TwoBoneIK : InverseKinematics
{
    private const float LiftRate = 15f;    // how fast a foot follows a step up or down (per second)
    private const float NearGround = 0.15f;   // a foot tilts with the ground when it is this close (metres)

    /// <summary>The bone at the end that has to reach the target: a hand or a foot.</summary>
    public string Bone = "";

    /// <summary>The bone that bends, the forearm or the shin (empty: the one <see cref="Bone"/> hangs on).</summary>
    public string MiddleBone = "";

    /// <summary>The bone it all hangs on, the upper arm or the thigh (empty: the one <see cref="MiddleBone"/> hangs on).</summary>
    public string UpperBone = "";

    /// <summary>Name of an object the elbow or knee points to (empty: it bends the way the animation does).</summary>
    public string BendTarget = "";

    /// <summary>The hand or foot keeps the direction the animation gave it instead of turning with the forearm or shin.</summary>
    public bool KeepRotation = true;

    /// <summary>
    /// For a foot, when it has no target: it is lifted onto whatever solid thing is under it, so it does not sink into
    /// stairs and slopes, and tilts with the ground. It is never pulled down.
    /// </summary>
    public bool PlantOnGround;

    /// <summary>Height of the foot's bone (the ankle) above the sole, in metres.</summary>
    public float FootHeight = 0.1f;

    /// <summary>The highest step the foot is lifted onto, in metres.</summary>
    public float StepHeight = 0.5f;

    private float _lift;
    private bool _planted;

    public override void OnLateUpdate(float deltaTime)
    {
        float weight = Math.Clamp(Weight, 0f, 1f);
        if (weight <= 0f || Self.Pose is not { } pose) { _planted = false; return; }
        if (!FindChain(pose, out int upper, out int middle, out int end)) return;

        var world = Self.Transform.WorldMatrix;
        if (MathF.Abs(world.Determinant) < 1e-12f) return;
        var toModel = Matrix4.Invert(world);
        pose.UpdateNodes();
        var from = pose.NodeMatrix(end).ExtractTranslation();

        Vector3 target;
        var tilt = Vector3.Zero;
        if (Aim is { } aim)
        {
            _planted = false;
            target = Vector3.TransformPosition(aim, toModel);
        }
        else if (PlantOnGround)
        {
            var foot = Vector3.TransformPosition(from, world);
            var (lift, normal) = Ground(foot, deltaTime);
            target = Vector3.TransformPosition(foot + Vector3.UnitY * lift, toModel);
            tilt = Arc(Vector3.TransformVector(Vector3.UnitY, toModel).Normalized(), Vector3.TransformVector(normal, toModel).Normalized());
        }
        else return;

        Solve(pose, upper, middle, end, Vector3.Lerp(from, target, weight), toModel);
        if (tilt != Vector3.Zero) pose.Reach(end, Turn(tilt * weight));
        pose.Update();
    }

    private bool FindChain(SkeletonPose pose, out int upper, out int middle, out int end)
    {
        upper = middle = -1;
        end = FindBone(pose, Bone);
        if (end < 0) return false;
        var parents = pose.Skeleton.Parents;
        middle = MiddleBone.Length > 0 ? FindBone(pose, MiddleBone) : parents[end];
        if (middle >= 0) upper = UpperBone.Length > 0 ? FindBone(pose, UpperBone) : parents[middle];

        bool Below(int node, int above)
        {
            while (node > above) node = parents[node];
            return node == above;
        }
        if (upper >= 0 && upper < middle && middle < end && Below(end, middle) && Below(middle, upper)) return true;
        Warn($"'{Bone}' needs two bones above it, each hanging on the other.");
        return false;
    }

    /// <summary>Everything in the model's space: a triangle whose sides are the two bones and the way to the target.</summary>
    private void Solve(SkeletonPose pose, int upper, int middle, int end, Vector3 target, Matrix4 toModel)
    {
        var a = pose.NodeMatrix(upper).ExtractTranslation();
        var b = pose.NodeMatrix(middle).ExtractTranslation();
        var c = pose.NodeMatrix(end).ExtractTranslation();
        float first = (b - a).Length, second = (c - b).Length, reach = first + second;
        if (first < 1e-6f * reach || second < 1e-6f * reach || reach < 1e-9f) return;
        if ((target - c).Length < 1e-6f * reach && BendTarget.Length == 0) return;   // it is there already
        var way = target - a;
        if (way.Length < 1e-5f * reach) return;
        // Out of reach it stretches towards the target; too close, it folds as far as it goes
        float distance = Math.Clamp(way.Length, MathF.Abs(first - second) + 1e-4f * reach, reach * 0.9999f);
        way.Normalize();

        // Which way it bends now. A straight limb does not say: forward (-Z) then, like a knee.
        var before = (c - a).Length > 1e-5f * reach ? (c - a).Normalized() : (b - a).Normalized();
        var bend = Across(b - a, before) ?? Across(-Vector3.UnitZ, before) ?? Side(before);
        var newBend = Across(Vector3.TransformRow(bend, Turn(Arc(before, way))), way) ?? Side(way);
        if (Place(BendTarget) is { } pointTo && Across(Vector3.TransformPosition(pointTo, toModel) - a, way) is { } asked) newBend = asked;

        float cosine = Math.Clamp((first * first + distance * distance - second * second) / (2f * first * distance), -1f, 1f);
        var elbow = a + (way * cosine + newBend * MathF.Sqrt(1f - cosine * cosine)) * first;
        var hand = a + way * distance;

        // The upper bone turns with the plane of the bend, so the middle one only has to open or close like a hinge
        var upperTurn = Matrix3.Transpose(Frame((b - a).Normalized(), Vector3.Cross(bend, before))) *
                        Frame((elbow - a).Normalized(), Vector3.Cross(newBend, way));
        pose.Reach(upper, upperTurn);
        pose.UpdateNodes();
        var now = pose.NodeMatrix(middle).ExtractTranslation();
        var middleTurn = Turn(Arc((pose.NodeMatrix(end).ExtractTranslation() - now).Normalized(), (hand - now).Normalized()));
        pose.Reach(middle, middleTurn);
        if (KeepRotation) pose.Reach(end, Matrix3.Transpose(upperTurn * middleTurn));
    }

    private static Matrix3 Frame(Vector3 along, Vector3 normal) => new(along, normal, Vector3.Cross(along, normal));

    /// <summary>How much the foot has to rise to stand on what is under it, and which way that faces (up while the foot is in the air).</summary>
    private (float lift, Vector3 normal) Ground(Vector3 foot, float deltaTime)
    {
        float wanted = 0f;
        var normal = Vector3.UnitY;
        float up = MathF.Max(StepHeight, 0f);
        if (Under(foot + Vector3.UnitY * up, up + FootHeight + NearGround) is { } hit && hit.Normal.Y > 0.5f)
        {
            float above = foot.Y - FootHeight - hit.Point.Y;
            wanted = MathF.Max(-above, 0f);
            normal = Vector3.Lerp(Vector3.UnitY, hit.Normal, 1f - Math.Clamp(above / NearGround, 0f, 1f)).Normalized();
        }
        _lift = _planted ? _lift + (wanted - _lift) * (1f - MathF.Exp(-LiftRate * deltaTime)) : wanted;
        _planted = true;
        return (_lift, normal);
    }

    /// <summary>The first solid thing below, other than the character itself (the collider may be on the object this one hangs on).</summary>
    private PhysicsHit? Under(Vector3 from, float length)
    {
        var ignore = Self;
        while (ignore.Collision == CollisionMode.None && ignore.Parent != null) ignore = ignore.Parent;
        return Scene.PhysicsRaycast(from, -Vector3.UnitY, length, out var hit, ignore) ? hit : null;
    }
}
