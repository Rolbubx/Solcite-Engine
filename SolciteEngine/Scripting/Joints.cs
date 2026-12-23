using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Core.Physics;
using SolciteEngine.Utils;
using NVec3 = System.Numerics.Vector3;
using NQuat = System.Numerics.Quaternion;

namespace SolciteEngine.Scripting;

/// <summary>
/// Base of the joints: ties this object's <see cref="Rigidbody"/> to the Rigidbody of another object (<see cref="Target"/>)
/// or to the world. Put the joint on the object that moves; set <see cref="Target"/> to the name of the other object
/// (leave it empty to hold on to a fixed point in the air). The joint is made, already satisfied, the first time both
/// bodies exist, so you place the two objects as you want them and press Play.
/// </summary>
public abstract class PhysicsJoint : Script
{
    /// <summary>Name of the object to connect to (it needs a Rigidbody). Empty = the world: the joint point stays where it is.</summary>
    public string Target = "";

    /// <summary>Where the joint is, relative to this object's origin (in its own, scaled, space): a door's hinge is at its edge.</summary>
    public Vector3 Anchor;

    private ConstraintHandle[] _constraints = Array.Empty<ConstraintHandle>();
    private BodyHandle _worldAnchor;
    private bool _hasWorldAnchor, _created, _warned;
    private PhysicsWorld? _world;
    private Rigidbody? _selfBody, _otherBody;
    private BodyHandle _selfHandle, _otherHandle;

    /// <summary>True once the joint exists in the simulation.</summary>
    [NotAParameter]
    public bool IsConnected => _created;

    public override void OnFixedUpdate(float fixedDeltaTime)
    {
        if (!_created) TryCreate();
    }

    public override void OnDestroy()
    {
        if (!_created || _world == null) return;
        // When either body is gone Bepu already dropped the constraints (and may have given their handles to new ones).
        bool selfAlive = _selfBody?.Body != null && _selfBody.Body.BodyHandle == _selfHandle;
        bool otherAlive = _otherBody == null || (_otherBody.Body != null && _otherBody.Body.BodyHandle == _otherHandle);
        if (!selfAlive || !otherAlive)
        {
            if (_hasWorldAnchor && !_world.IsDisposed && _world.Simulation.Bodies.BodyExists(_worldAnchor)) _world.Simulation.Bodies.Remove(_worldAnchor);
            _created = false;
            return;
        }
        var solver = _world.Simulation.Solver;
        foreach (var handle in _constraints)
            if (solver.ConstraintExists(handle)) solver.Remove(handle);
        if (_hasWorldAnchor && _world.Simulation.Bodies.BodyExists(_worldAnchor)) _world.Simulation.Bodies.Remove(_worldAnchor);
        _created = false;
    }

    /// <summary>Adds the constraints for the connection described by <paramref name="frame"/>.</summary>
    protected abstract ConstraintHandle[] Build(PhysicsWorld world, JointFrame frame);

    /// <summary>Where the two bodies and the joint point are, everything in world space, when the joint is made.</summary>
    protected readonly struct JointFrame
    {
        public BodyHandle A { get; init; }
        public BodyHandle B { get; init; }
        public NVec3 PositionA { get; init; }
        public NVec3 PositionB { get; init; }
        public NQuat RotationA { get; init; }
        public NQuat RotationB { get; init; }
        public NVec3 Anchor { get; init; }
        public NQuat ObjectRotation { get; init; }

        /// <summary>The joint point in body A's local space.</summary>
        public NVec3 LocalAnchorA => NVec3.Transform(Anchor - PositionA, NQuat.Inverse(RotationA));

        /// <summary>The joint point in body B's local space.</summary>
        public NVec3 LocalAnchorB => NVec3.Transform(Anchor - PositionB, NQuat.Inverse(RotationB));

        /// <summary>A direction given in this object's space, in body A's local space.</summary>
        public NVec3 LocalDirectionA(NVec3 objectDirection) => NVec3.Transform(NVec3.Transform(objectDirection, ObjectRotation), NQuat.Inverse(RotationA));

        public NVec3 LocalDirectionB(NVec3 objectDirection) => NVec3.Transform(NVec3.Transform(objectDirection, ObjectRotation), NQuat.Inverse(RotationB));

        public NVec3 WorldDirection(NVec3 objectDirection) => NVec3.Transform(objectDirection, ObjectRotation);
    }

    private void TryCreate()
    {
        var self = Self.GetScript<Rigidbody>();
        if (self == null)
        {
            Warn($"'{Self.Name}' has a {GetType().Name} but no Rigidbody: add one.");
            return;
        }
        if (self.Body == null) return;   // not simulated yet

        Rigidbody? other = null;
        if (!string.IsNullOrEmpty(Target))
        {
            var targetObject = Scene.Find(Target);
            if (targetObject == null || targetObject == Self)
            {
                Warn($"{GetType().Name} on '{Self.Name}': there is no other object named '{Target}'.");
                return;
            }
            other = targetObject.GetScript<Rigidbody>();
            if (other == null)
            {
                Warn($"{GetType().Name} on '{Self.Name}': '{Target}' has no Rigidbody.");
                return;
            }
            if (other.Body == null) return;   // it starts a moment later
        }

        _world = Scene.GetPhysics();
        var bodies = _world.Simulation.Bodies;
        var a = bodies.GetBodyReference(self.Body.BodyHandle);

        var obj = Self;
        var objectRotation = PhysicsWorld.ToN(obj.Transform.WorldRotation);
        var scale = obj.Transform.WorldMatrix.ExtractScale();
        var anchor = PhysicsWorld.ToN(obj.Transform.WorldPosition) + NVec3.Transform(PhysicsWorld.ToN(Anchor * scale), objectRotation);

        BodyHandle handleB;
        NVec3 positionB;
        NQuat rotationB;
        if (other != null)
        {
            handleB = other.Body!.BodyHandle;
            var b = bodies.GetBodyReference(handleB);
            positionB = b.Pose.Position;
            rotationB = b.Pose.Orientation;
        }
        else
        {
            // The world: an immovable, shapeless body sitting where the joint is, turned like body A so axes line up.
            positionB = anchor;
            rotationB = a.Pose.Orientation;
            handleB = bodies.Add(BodyDescription.CreateKinematic(new RigidPose(positionB, rotationB), new CollidableDescription(), new BodyActivityDescription(-1f)));
            _worldAnchor = handleB;
            _hasWorldAnchor = true;
        }

        var frame = new JointFrame
        {
            A = self.Body.BodyHandle,
            B = handleB,
            PositionA = a.Pose.Position,
            RotationA = a.Pose.Orientation,
            PositionB = positionB,
            RotationB = rotationB,
            Anchor = anchor,
            ObjectRotation = objectRotation,
        };
        _constraints = Build(_world, frame);
        _created = true;
        _selfBody = self;
        _otherBody = other;
        _selfHandle = frame.A;
        _otherHandle = frame.B;
        self.Wake();
        other?.Wake();
    }

    private void Warn(string message)
    {
        if (_warned) return;
        _warned = true;
        Log.Warn(message);
    }

    /// <summary>A quaternion whose local Z axis is <paramref name="axis"/> (the basis Bepu's twist limit measures around).</summary>
    protected static NQuat BasisAround(NVec3 axis)
    {
        axis = NVec3.Normalize(axis);
        var helper = MathF.Abs(axis.Y) < 0.9f ? NVec3.UnitY : NVec3.UnitX;
        var x = NVec3.Normalize(NVec3.Cross(helper, axis));
        var y = NVec3.Cross(axis, x);
        var matrix = new System.Numerics.Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, axis.X, axis.Y, axis.Z, 0f, 0f, 0f, 0f, 1f);
        return NQuat.Normalize(NQuat.CreateFromRotationMatrix(matrix));
    }
}

/// <summary>
/// A hinge: the object turns around <see cref="Axis"/> at the <see cref="PhysicsJoint.Anchor"/> and nothing else. Doors, lids,
/// drawbridges, wheels. Add <see cref="UseLimits"/> to stop it at an angle, <see cref="UseMotor"/> to turn it by itself.
/// </summary>
public class HingeJoint : PhysicsJoint
{
    /// <summary>The axis it turns around, in this object's own space (up = a door).</summary>
    public Vector3 Axis = Vector3.UnitY;

    /// <summary>
    /// Stops the swing between <see cref="MinAngle"/> and <see cref="MaxAngle"/>, measured from how it was placed. The stops
    /// are soft: a very hard hit goes a few degrees past before it is held.
    /// </summary>
    public bool UseLimits;

    /// <summary>Lowest angle in degrees (a negative angle turns the other way) when <see cref="UseLimits"/> is on.</summary>
    public float MinAngle = -90f;

    /// <summary>Highest angle in degrees when <see cref="UseLimits"/> is on.</summary>
    public float MaxAngle = 90f;

    /// <summary>Turns the hinge by itself at <see cref="MotorSpeed"/>, like a wheel motor or a drawbridge winch.</summary>
    public bool UseMotor;

    /// <summary>Target speed in degrees per second.</summary>
    public float MotorSpeed = 90f;

    /// <summary>The most torque the motor may use (N·m): low values give way when something resists.</summary>
    public float MotorForce = 100f;

    protected override ConstraintHandle[] Build(PhysicsWorld world, JointFrame f)
    {
        var solver = world.Simulation.Solver;
        var axis = Axis.LengthSquared > 1e-8f ? Vector3.Normalize(Axis) : Vector3.UnitY;
        var objectAxis = PhysicsWorld.ToN(axis);
        var handles = new List<ConstraintHandle>
        {
            solver.Add(f.A, f.B, new Hinge
            {
                LocalOffsetA = f.LocalAnchorA,
                LocalHingeAxisA = f.LocalDirectionA(objectAxis),
                LocalOffsetB = f.LocalAnchorB,
                LocalHingeAxisB = f.LocalDirectionB(objectAxis),
                SpringSettings = new SpringSettings(30f, 1f),
            }),
        };

        if (UseLimits)
        {
            var worldAxis = f.WorldDirection(objectAxis);
            var basisA = BasisAround(f.LocalDirectionA(objectAxis));
            // B's basis is whatever lines up with A's right now, so the angle starts at zero
            var worldBasisA = NQuat.Concatenate(basisA, f.RotationA);
            var basisB = NQuat.Concatenate(worldBasisA, NQuat.Inverse(f.RotationB));
            handles.Add(solver.Add(f.A, f.B, new TwistLimit
            {
                LocalBasisA = basisA,
                LocalBasisB = basisB,
                MinimumAngle = MathUtil.Deg2Rad * MathF.Min(MinAngle, MaxAngle),
                MaximumAngle = MathUtil.Deg2Rad * MathF.Max(MinAngle, MaxAngle),
                // A soft, heavily damped stop: a stiff one (30 Hz) throws the door back off the stop at a quarter of its speed
                SpringSettings = new SpringSettings(3f, 5f),
            }));
            _ = worldAxis;
        }

        if (UseMotor)
        {
            handles.Add(solver.Add(f.A, f.B, new AngularAxisMotor
            {
                LocalAxisA = f.LocalDirectionA(objectAxis),
                TargetVelocity = MotorSpeed * MathUtil.Deg2Rad,
                Settings = new MotorSettings(MathF.Max(MotorForce, 0f), 0.01f),
            }));
        }
        return handles.ToArray();
    }
}

/// <summary>A ball-and-socket: the object can turn any way around the <see cref="PhysicsJoint.Anchor"/> but cannot come off it. Ropes, chains, ragdoll limbs, a wrecking ball.</summary>
public class BallJoint : PhysicsJoint
{
    protected override ConstraintHandle[] Build(PhysicsWorld world, JointFrame f) => new[]
    {
        world.Simulation.Solver.Add(f.A, f.B, new BallSocket
        {
            LocalOffsetA = f.LocalAnchorA,
            LocalOffsetB = f.LocalAnchorB,
            SpringSettings = new SpringSettings(30f, 1f),
        }),
    };
}

/// <summary>Glues the object to the other one (or to the world): it keeps the position and angle it had when the game started, however hard it is hit.</summary>
public class FixedJoint : PhysicsJoint
{
    protected override ConstraintHandle[] Build(PhysicsWorld world, JointFrame f) => new[]
    {
        world.Simulation.Solver.Add(f.A, f.B, new Weld
        {
            LocalOffset = NVec3.Transform(f.PositionB - f.PositionA, NQuat.Inverse(f.RotationA)),
            LocalOrientation = NQuat.Concatenate(f.RotationB, NQuat.Inverse(f.RotationA)),
            SpringSettings = new SpringSettings(30f, 1f),
        }),
    };
}

/// <summary>A spring between the <see cref="PhysicsJoint.Anchor"/> and the other object (or, with no Target, the spot where the anchor started): it pulls and pushes to keep <see cref="RestLength"/>. Bungees, suspension, tethers.</summary>
public class SpringJoint : PhysicsJoint
{
    /// <summary>The length it wants to be. Negative = however far apart the two anchors are when the game starts.</summary>
    public float RestLength = -1f;

    /// <summary>How stiff it is, in oscillations per second (0.5 = a slow bounce, 5 = a taut rope).</summary>
    public float Frequency = 2f;

    /// <summary>How quickly the bouncing dies down (0 = it never stops, 1 = no overshoot).</summary>
    public float Damping = 0.3f;

    protected override ConstraintHandle[] Build(PhysicsWorld world, JointFrame f)
    {
        float length = RestLength >= 0f ? RestLength : MathF.Max((NVec3.Transform(f.LocalAnchorB, f.RotationB) + f.PositionB - (NVec3.Transform(f.LocalAnchorA, f.RotationA) + f.PositionA)).Length(), 0.01f);
        return new[]
        {
            world.Simulation.Solver.Add(f.A, f.B, new DistanceServo
            {
                LocalOffsetA = f.LocalAnchorA,
                LocalOffsetB = f.LocalAnchorB,
                TargetDistance = length,
                ServoSettings = ServoSettings.Default,
                SpringSettings = new SpringSettings(MathF.Max(Frequency, 0.05f), Math.Clamp(Damping, 0f, 10f)),
            }),
        };
    }
}
