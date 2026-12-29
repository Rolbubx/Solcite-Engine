using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Physics;
using BepuPhysics;
using NVec3 = System.Numerics.Vector3;
using NQuat = System.Numerics.Quaternion;

namespace SolciteEngine.Scripting;

/// <summary>How <see cref="Rigidbody.AddForce(Vector3, ForceMode)"/> and <see cref="Rigidbody.AddTorque"/> interpret their value.</summary>
public enum ForceMode
{
    /// <summary>A force in newtons, applied over the time step: call it every fixed step (<see cref="Script.OnFixedUpdate"/>) to push continuously.</summary>
    Force,

    /// <summary>An instant push in newton-seconds: the speed changes by <c>value / mass</c>.</summary>
    Impulse,

    /// <summary>A continuous acceleration in m/s², whatever the mass.</summary>
    Acceleration,

    /// <summary>An instant change of speed in m/s, whatever the mass.</summary>
    VelocityChange,
}

/// <summary>
/// Makes its object a physical body: it falls, collides with everything solid, tumbles, stacks, slides, bounces and can be
/// pushed from scripts. Its shape comes from the object's <see cref="GameObject.Collision"/> (Box, Sphere, Capsule; Mesh
/// becomes the convex hull of the model while the body moves). Solid objects without a Rigidbody (the ground, walls, terrain)
/// are the static world. Add it in the editor (Add script) and press Play.
/// </summary>
/// <example>
/// <code>
/// // A crate that jumps when you press Space
/// var rb = Self.GetScript&lt;Rigidbody&gt;();
/// rb.AddForce(Vector3.UnitY * 5f, ForceMode.VelocityChange);
/// </code>
/// </example>
[SolExport("body")]
public class Rigidbody : Script
{
    /// <summary>Mass in kilograms: heavier bodies are harder to push and push lighter ones around.</summary>
    [SolExport]
    public float Mass = 1f;

    /// <summary>Air resistance on the speed (0 = none, higher = it slows down on its own).</summary>
    [SolExport]
    public float Drag = 0.05f;

    /// <summary>Air resistance on the spin.</summary>
    [SolExport]
    public float AngularDrag = 0.1f;

    /// <summary>Grip against other surfaces (0 = ice, 1 = rubber). The two surfaces' values are averaged.</summary>
    [SolExport]
    public float Friction = 0.6f;

    /// <summary>How much of its speed comes back after a hit (0 = dead stop, 1 = a perfect ball). The higher of the two surfaces counts.</summary>
    [SolExport]
    public float Bounciness;

    /// <summary>False makes it ignore gravity (a balloon, a space ship).</summary>
    [SolExport]
    public bool UseGravity = true;

    /// <summary>
    /// A kinematic body is moved by you (its Transform) and not by forces: it pushes dynamic bodies out of the way but
    /// nothing pushes it. Use it for lifts, moving platforms and a player moved with <c>MoveAndSlide</c>.
    /// </summary>
    [SolExport]
    public bool IsKinematic;

    /// <summary>
    /// A trigger is a zone: nothing bumps into it, but its scripts get <see cref="Script.OnTriggerEnter"/> and
    /// <see cref="Script.OnTriggerExit"/> when a Rigidbody (dynamic or kinematic) enters or leaves it. It stays where its Transform puts it.
    /// </summary>
    [SolExport]
    public bool IsTrigger;

    /// <summary>Keeps the body from turning over (a character standing upright, a barrel that must not tip).</summary>
    [SolExport]
    public bool LockRotation;

    /// <summary>Ask for continuous collision detection: needed for bullets and other tiny, very fast things that would tunnel through walls.</summary>
    public bool FastMoving;

    /// <summary>
    /// How it floats, as its density compared with water, whatever its <see cref="Mass"/>: 0.5 rides half under, 0.2 high like
    /// a cork, above 1 it sinks. 0 = water does nothing to it. Counts in seas and lakes and in water that flows.
    /// </summary>
    public float FloatDensity = 0.5f;

    /// <summary>How hard water holds it back, and how readily a current takes it along.</summary>
    public float WaterDrag = 1.5f;

    // ---- runtime state (never saved) ---------------------------------------------------------------

    private PhysicsWorld.Collider? _body;
    private PhysicsWorld? _world;
    private PhysicsWorld.ShapeEntry? _shape;
    private NVec3 _force, _torque;
    private NVec3 _prevPosition, _currentPosition;
    private NQuat _prevRotation = NQuat.Identity, _currentRotation = NQuat.Identity;
    private Vector3 _lastPosition;
    private Quaternion _lastRotation = Quaternion.Identity;
    private float _appliedMass;
    private bool _appliedKinematic;
    private bool _wasAwake = true;
    private float _waterSeen = float.MinValue;   // the surface and the current when it last moved
    private Vector2 _flowSeen;
    private Vector3 _floatSize;
    private bool _floatsByScript;

    internal PhysicsWorld.Collider? Body => _body;

    /// <summary>True while the body exists in the simulation (from <see cref="Script.OnStart"/> until the script goes).</summary>
    [NotAParameter]
    public bool IsSimulated => _body != null;

    /// <summary>The speed in m/s (world space). Setting it changes how the body moves right now.</summary>
    [NotAParameter]
    [SolExport]
    public Vector3 Velocity
    {
        get => _body == null ? Vector3.Zero : PhysicsWorld.FromN(_world!.Reference(_body).Velocity.Linear);
        set
        {
            if (_body == null) return;
            var reference = _world!.Reference(_body);
            reference.Velocity.Linear = PhysicsWorld.ToN(value);
            reference.Awake = true;
        }
    }

    /// <summary>The spin in radians per second around each world axis.</summary>
    [NotAParameter]
    [SolExport]
    public Vector3 AngularVelocity
    {
        get => _body == null ? Vector3.Zero : PhysicsWorld.FromN(_world!.Reference(_body).Velocity.Angular);
        set
        {
            if (_body == null) return;
            var reference = _world!.Reference(_body);
            reference.Velocity.Angular = PhysicsWorld.ToN(value);
            reference.Awake = true;
        }
    }

    /// <summary>True when the body came to rest and the simulation put it to sleep (it wakes up when something hits it).</summary>
    [NotAParameter]
    [SolExport]
    public bool IsSleeping => _body != null && !_world!.Reference(_body).Awake;

    // ---- forces ------------------------------------------------------------------------------------

    /// <summary>Pushes the body through its centre of mass. See <see cref="ForceMode"/>.</summary>
    /// <example>
    /// <code>
    /// var rb = Self.GetScript&lt;Rigidbody&gt;();
    /// rb.AddForce(Vector3.UnitZ * 20f);                          // a steady push, every frame it is called
    /// rb.AddForce(Vector3.UnitY * 8f, ForceMode.VelocityChange); // an instant jump, whatever the mass
    /// </code>
    /// </example>
    [SolExport]
    public void AddForce(Vector3 force, ForceMode mode = ForceMode.Force)
    {
        if (_body == null || IsKinematic || IsTrigger) return;
        var f = PhysicsWorld.ToN(force);
        switch (mode)
        {
            case ForceMode.Force: _force += f; break;
            case ForceMode.Acceleration: _force += f * Mass; break;
            case ForceMode.Impulse: ApplyImpulse(f); break;
            default: ApplyImpulse(f * Mass); break;
        }
    }

    /// <summary>Pushes the body at a world point: off-centre pushes make it spin as well.</summary>
    [SolExport]
    public void AddForceAtPosition(Vector3 force, Vector3 worldPoint, ForceMode mode = ForceMode.Force)
    {
        if (_body == null || IsKinematic || IsTrigger) return;
        var reference = _world!.Reference(_body);
        var offset = PhysicsWorld.ToN(worldPoint) - reference.Pose.Position;
        var f = PhysicsWorld.ToN(force);
        if (mode == ForceMode.Acceleration || mode == ForceMode.VelocityChange) f *= Mass;
        if (mode == ForceMode.Impulse || mode == ForceMode.VelocityChange)
        {
            reference.ApplyImpulse(f, offset);
            reference.Awake = true;
        }
        else
        {
            _force += f;
            _torque += NVec3.Cross(offset, f);
        }
    }

    /// <summary>Spins the body around a world axis (the vector's direction; its length is the strength).</summary>
    [SolExport]
    public void AddTorque(Vector3 torque, ForceMode mode = ForceMode.Force)
    {
        if (_body == null || IsKinematic || IsTrigger) return;
        var t = PhysicsWorld.ToN(torque);
        if (mode == ForceMode.Acceleration || mode == ForceMode.VelocityChange) t *= Mass;
        if (mode == ForceMode.Impulse || mode == ForceMode.VelocityChange)
        {
            var reference = _world!.Reference(_body);
            reference.ApplyAngularImpulse(t);
            reference.Awake = true;
        }
        else _torque += t;
    }

    /// <summary>Wakes the body up if it was asleep.</summary>
    [SolExport]
    public void Wake()
    {
        if (_body == null) return;
        var reference = _world!.Reference(_body);
        reference.Awake = true;
    }

    private void ApplyImpulse(NVec3 impulse)
    {
        var reference = _world!.Reference(_body!);
        reference.ApplyLinearImpulse(impulse);
        reference.Awake = true;
    }

    // ---- lifecycle ---------------------------------------------------------------------------------

    public override void OnStart()
    {
        _world = Scene.GetPhysics();
        var obj = Self;
        _shape = _world.ShapeFor(obj, dynamic: !IsKinematic && !IsTrigger);

        var rotation = obj.Transform.WorldRotation;
        var position = obj.Transform.WorldPosition + Vector3.Transform(PhysicsWorld.FromN(_shape.Center), rotation);
        var pose = new RigidPose(PhysicsWorld.ToN(position), PhysicsWorld.ToN(rotation));

        _body = _world.AddBody(this, obj, _shape, pose, Mass, IsKinematic, IsTrigger, LockRotation, FastMoving, Friction, Bounciness);
        _appliedMass = Mass;
        _appliedKinematic = IsKinematic;
        _prevPosition = _currentPosition = pose.Position;
        _prevRotation = _currentRotation = pose.Orientation;
        _lastPosition = obj.Transform.WorldPosition;
        _lastRotation = obj.Transform.WorldRotation;
        _floatSize = obj.Model.Bounds.Size * obj.Transform.WorldMatrix.ExtractScale();
        _floatsByScript = obj.Scripts.Any(s => s.GetType().Name == "Buoyancy");   // a script of the project: it moves the object itself
    }

    public override void OnDestroy()
    {
        if (_body != null) _world?.RemoveBody(_body);
        _body = null;
    }

    // ---- called by the PhysicsWorld around each fixed step -----------------------------------------

    internal void BeforeStep(float dt)
    {
        if (_body == null) return;
        var world = _world!;
        var reference = world.Reference(_body);
        int handle = _body.BodyHandle.Value;

        // Settings you can change while playing.
        _body.Friction = Friction;
        _body.Bounce = Bounciness;
        world.GravityScale[handle] = UseGravity && !IsTrigger ? 1f : 0f;
        world.LinearDamping[handle] = IsTrigger ? 0f : Drag;
        world.AngularDamping[handle] = IsTrigger ? 0f : AngularDrag;
        if (!IsKinematic && !IsTrigger && !_appliedKinematic && MathF.Abs(Mass - _appliedMass) > 1e-6f && _shape?.Inertia != null)
        {
            var inertia = _shape.Inertia(Math.Max(Mass, 0.0001f));
            if (LockRotation) inertia.InverseInertiaTensor = default;
            reference.LocalInertia = inertia;
            _appliedMass = Mass;
        }

        var obj = Self;
        var objectPosition = obj.Transform.WorldPosition;
        var objectRotation = obj.Transform.WorldRotation;
        var rotation = PhysicsWorld.ToN(objectRotation);
        var center = PhysicsWorld.ToN(Vector3.Transform(PhysicsWorld.FromN(_shape!.Center), objectRotation));
        var target = PhysicsWorld.ToN(objectPosition) + center;

        if (IsTrigger)
        {
            // A trigger just sits where its object is.
            reference.Pose = new RigidPose(target, rotation);
            reference.Velocity = default;
        }
        else if (IsKinematic)
        {
            // Carried bodies need a velocity, not a teleport: move the body so it lands on the object this step.
            reference.Velocity.Linear = (target - reference.Pose.Position) / dt;
            var delta = rotation * NQuat.Inverse(reference.Pose.Orientation);
            if (delta.W < 0f) delta = new NQuat(-delta.X, -delta.Y, -delta.Z, -delta.W);
            float sinHalf = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
            float angle = 2f * MathF.Atan2(sinHalf, delta.W);
            reference.Velocity.Angular = sinHalf > 1e-6f ? new NVec3(delta.X, delta.Y, delta.Z) / sinHalf * (angle / dt) : NVec3.Zero;
            reference.Awake = true;
        }
        else
        {
            // Moved by a script (obj.Position = ...)? Then the body follows: a teleport.
            bool moved = (objectPosition - _lastPosition).LengthSquared > 1e-8f
                || MathF.Abs(objectRotation.X * _lastRotation.X + objectRotation.Y * _lastRotation.Y + objectRotation.Z * _lastRotation.Z + objectRotation.W * _lastRotation.W) < 0.999999f;
            if (moved)
            {
                reference.Pose = new RigidPose(target, rotation);
                reference.Awake = true;
            }

            if (_force != NVec3.Zero) { reference.ApplyLinearImpulse(_force * dt); reference.Awake = true; }
            if (_torque != NVec3.Zero) { reference.ApplyAngularImpulse(_torque * dt); reference.Awake = true; }
            if (FloatDensity > 0f && !_floatsByScript) Float(reference, dt);
        }
        _force = _torque = NVec3.Zero;
    }

    /// <summary>
    /// Water lifts the body, slows it down and carries it along. Its box is cut into eight, each part pushed for how much
    /// of it is under: so it also tilts with the waves, and rolls over if it is top-heavy.
    /// </summary>
    private void Float(BodyReference reference, float dt)
    {
        var scene = Scene;
        if (scene.Waters.Count == 0 && scene.Fluids.Count == 0) return;

        // A sleeping body wakes up when the water that reaches it changes
        var middle = PhysicsWorld.FromN(reference.Pose.Position);
        if (!scene.TryGetWater(middle, out float level, out var stream)) level = float.MinValue;
        float reach = _floatSize.Length * 0.5f;
        level = Math.Clamp(level, middle.Y - reach, middle.Y + reach);
        if (level <= middle.Y - reach) stream = Vector2.Zero;
        if (!reference.Awake)
        {
            if (MathF.Abs(level - _waterSeen) < 0.02f && (stream - _flowSeen).Length < 0.15f) return;
            reference.Awake = true;
        }
        (_waterSeen, _flowSeen) = (level, stream);

        var rotation = reference.Pose.Orientation;
        var quarter = PhysicsWorld.ToN(_floatSize) * 0.25f;
        var x = NVec3.Transform(new NVec3(quarter.X, 0f, 0f), rotation);
        var y = NVec3.Transform(new NVec3(0f, quarter.Y, 0f), rotation);
        var z = NVec3.Transform(new NVec3(0f, 0f, quarter.Z), rotation);
        float half = MathF.Max(MathF.Abs(x.Y) + MathF.Abs(y.Y) + MathF.Abs(z.Y), 0.005f);   // height of a part, halved

        float density = MathF.Max(FloatDensity, 0.05f);
        float weight = UseGravity ? scene.Gravity.Length : 0f;
        var up = weight > 0f ? PhysicsWorld.ToN(-scene.Gravity) / weight : NVec3.UnitY;
        float settle = 4f / MathF.Max(MathF.Sqrt(density), 0.3f);   // bobbing pushes water around and dies out fast
        float part = 0.125f / reference.LocalInertia.InverseMass;
        for (int i = 0; i < 8; i++)
        {
            var offset = ((i & 1) == 0 ? x : -x) + ((i & 2) == 0 ? y : -y) + ((i & 4) == 0 ? z : -z);
            var point = PhysicsWorld.FromN(reference.Pose.Position + offset);
            if (!scene.TryGetWater(point, out float surface, out var flow)) continue;
            float under = Math.Clamp((surface - point.Y + half) / (2f * half), 0f, 1f);
            if (under <= 0f) continue;

            float speed = flow.Length;
            if (speed > 8f) flow *= 8f / speed;
            var slip = new NVec3(flow.X, 0f, flow.Y) - reference.Velocity.Linear - NVec3.Cross(reference.Velocity.Angular, offset);
            float hold = MathF.Max(WaterDrag, 0f) * (1f + 0.5f * slip.Length()) * under * dt;
            float sideways = 1f - MathF.Exp(-hold), vertical = 1f - MathF.Exp(-hold - (WaterDrag > 0f ? settle : 0f) * under * dt);
            var push = new NVec3(slip.X * sideways, slip.Y * vertical, slip.Z * sideways) + up * (weight * under / density * dt);
            reference.ApplyImpulse(push * part, offset);
        }
    }

    internal void SavePose()
    {
        if (_body == null) return;
        var pose = _world!.Reference(_body).Pose;
        _prevPosition = pose.Position;
        _prevRotation = pose.Orientation;
    }

    internal void AfterStep()
    {
        if (_body == null) return;
        var pose = _world!.Reference(_body).Pose;
        _currentPosition = pose.Position;
        _currentRotation = pose.Orientation;
    }

    /// <summary>Moves the object to where its body is, between the last two steps (<paramref name="alpha"/> 0..1).</summary>
    internal void WriteBack(float alpha)
    {
        if (_body == null || IsKinematic || IsTrigger) return;
        bool awake = _world!.Reference(_body).Awake;
        if (!awake && !_wasAwake) return;
        _wasAwake = awake;

        var position = NVec3.Lerp(_prevPosition, _currentPosition, alpha);
        var rotation = NQuat.Normalize(NQuat.Slerp(_prevRotation, _currentRotation, alpha));
        var worldRotation = PhysicsWorld.FromN(rotation);
        var objectPosition = PhysicsWorld.FromN(position) - Vector3.Transform(PhysicsWorld.FromN(_shape!.Center), worldRotation);

        var obj = Self;
        if (obj.Parent == null)
        {
            obj.Transform.Position = objectPosition;
            obj.Transform.Rotation = worldRotation;
        }
        else
        {
            var parent = obj.Parent.Transform;
            obj.Transform.Position = Vector3.TransformPosition(objectPosition, Matrix4.Invert(parent.WorldMatrix));
            obj.Transform.Rotation = worldRotation * parent.WorldRotation.Inverted();
        }
        _lastPosition = obj.Transform.WorldPosition;
        _lastRotation = obj.Transform.WorldRotation;
    }
}
