using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities;
using BepuUtilities.Memory;
using OpenTK.Mathematics;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;
using NVec3 = System.Numerics.Vector3;
using NQuat = System.Numerics.Quaternion;
using BepuMesh = BepuPhysics.Collidables.Mesh;

namespace SolciteEngine.Core.Physics;

/// <summary>What <see cref="PhysicsWorld.Raycast"/> hit: the object, the world point, the surface normal and the distance.</summary>
public readonly record struct PhysicsHit(GameObject Object, Vector3 Point, Vector3 Normal, float Distance);

/// <summary>
/// The rigid-body simulation of one <see cref="Scene"/> (BepuPhysics v2). Every enabled solid object without a
/// <see cref="Rigidbody"/> is part of the static world (triangle meshes use the model's BVH triangles, terrain included);
/// objects with a <see cref="Rigidbody"/> are simulated bodies. The world runs at a fixed time step (<see cref="FixedDelta"/>)
/// with an accumulator, and what is drawn is interpolated between the last two steps so a 144 Hz screen stays smooth.
/// It is created by the first Rigidbody that starts (<see cref="Scene.Physics"/>) and released when the last one goes.
/// </summary>
public sealed class PhysicsWorld : IDisposable
{
    /// <summary>The fixed time step in seconds (60 Hz).</summary>
    public const float FixedDelta = 1f / 60f;

    private const int MaxStepsPerFrame = 5;
    private const float TouchDepth = -0.02f;      // a contact this close counts as touching (the solver keeps resting bodies at ~0)

    private readonly Scene _scene;
    private readonly BufferPool _pool = new();
    private readonly Dictionary<ShapeKey, ShapeEntry> _shapes = new();

    // Everything that can be touched, by handle (index = handle value). Read from the narrow phase callbacks.
    private readonly List<Collider?> _bodyInfos = new();
    private readonly List<Collider?> _staticInfos = new();
    private readonly Dictionary<GameObject, Collider> _statics = new();
    private readonly List<Collider> _bodies = new();
    private readonly Dictionary<GameObject, Collider> _bodyByObject = new();

    // Contacts found by the narrow phase during the current step.
    private readonly List<Contact> _contacts = new();
    private HashSet<long> _touching = new();
    private HashSet<long> _touchingBefore = new();
    private readonly List<PhysicsEvent> _events = new();
    private readonly Dictionary<long, (Collider a, Collider b, NVec3 normal)> _pairInfo = new();

    private readonly List<GameObject> _buffer = new();
    private readonly List<GameObject> _staleBuffer = new();
    private float _accumulator;
    private int _nextId = 1;
    private bool _disposed;

    // Per-body integration settings, read by the pose integrator (index = body handle value).
    internal float[] GravityScale = new float[64];
    internal float[] LinearDamping = new float[64];
    internal float[] AngularDamping = new float[64];
    internal NVec3 Gravity;

    public PhysicsWorld(Scene scene)
    {
        _scene = scene;
        Simulation = Simulation.Create(_pool, new NarrowPhase(this), new PoseIntegrator(this), new SolveDescription(1, 4));
    }

    internal Simulation Simulation { get; }

    internal bool IsDisposed => _disposed;

    /// <summary>How many simulated bodies (rigidbodies, kinematic ones and triggers) the world holds.</summary>
    public int BodyCount => _bodies.Count;

    /// <summary>How many static colliders the world holds (every solid object without a Rigidbody).</summary>
    public int StaticCount => _statics.Count;

    /// <summary>Seconds of simulated time so far (steps taken times <see cref="FixedDelta"/>).</summary>
    public double Time { get; private set; }

    // ---- frame -------------------------------------------------------------------------------------

    /// <summary>
    /// Advances the world by one frame: brings the static world up to date, runs as many fixed steps as the frame
    /// time pays for (each preceded by <see cref="Script.OnFixedUpdate"/>), then moves every awake object to where it
    /// is drawn and raises the contact and trigger callbacks.
    /// </summary>
    internal void Advance(float deltaTime)
    {
        if (_disposed) return;
        _frame++;
        SyncStaticsOncePerFrame();
        Gravity = ToN(_scene.Gravity);

        _accumulator += Math.Clamp(deltaTime, 0f, 0.25f);
        int steps = 0;
        while (_accumulator >= FixedDelta && steps < MaxStepsPerFrame)
        {
            foreach (var root in _scene.Roots) root.RunFixedUpdate(FixedDelta);
            Step();
            _accumulator -= FixedDelta;
            steps++;
        }
        if (steps == MaxStepsPerFrame) _accumulator = 0f;   // too slow to keep up: drop the backlog instead of spiralling

        float alpha = _accumulator / FixedDelta;
        foreach (var body in _bodies) body.Owner?.WriteBack(alpha);
        DispatchEvents();
    }

    private void Step()
    {
        foreach (var body in _bodies) body.Owner?.BeforeStep(FixedDelta);

        _contacts.Clear();
        _touching.Clear();
        _pairInfo.Clear();
        foreach (var body in _bodies) body.Owner?.SavePose();
        Simulation.Timestep(FixedDelta);
        Time += FixedDelta;

        ApplyBounce();
        foreach (var body in _bodies) body.Owner?.AfterStep();

        // What touches now and did not before enters; what touched and no longer does exits.
        foreach (long key in _touching)
            if (!_touchingBefore.Contains(key) && _pairInfo.TryGetValue(key, out var info))
                _events.Add(new PhysicsEvent(true, info.a, info.b, info.normal));
        foreach (long key in _touchingBefore)
            if (!_touching.Contains(key) && _lastPairInfo.TryGetValue(key, out var info))
                _events.Add(new PhysicsEvent(false, info.a, info.b, info.normal));

        _lastPairInfo.Clear();
        foreach (var (key, info) in _pairInfo) _lastPairInfo[key] = info;
        (_touching, _touchingBefore) = (_touchingBefore, _touching);
    }

    private readonly Dictionary<long, (Collider a, Collider b, NVec3 normal)> _lastPairInfo = new();

    private void DispatchEvents()
    {
        if (_events.Count == 0) return;
        var events = _events.ToArray();
        _events.Clear();
        foreach (var e in events)
        {
            var a = e.A.Object;
            var b = e.B.Object;
            if (a == null || b == null || a.IsDestroyed || b.IsDestroyed) continue;
            bool trigger = e.A.IsTrigger || e.B.IsTrigger;
            var normal = FromN(e.Normal);
            Raise(a, b, -normal, e.Enter, trigger);
            Raise(b, a, normal, e.Enter, trigger);
        }
    }

    /// <summary>Tells <paramref name="self"/>'s scripts (and its OnCollision hook) that it touched <paramref name="other"/>.</summary>
    private static void Raise(GameObject self, GameObject other, Vector3 normal, bool enter, bool trigger)
    {
        foreach (var script in self.Scripts.ToArray())
        {
            if (!script.Enabled || !script.Started || self.IsDestroyed) continue;
            try
            {
                if (trigger)
                {
                    if (enter) script.OnTriggerEnter(other); else script.OnTriggerExit(other);
                }
                else if (enter)
                {
                    script.OnCollisionEnter(other, normal);
                    script.OnCollision(other, normal);
                }
                else script.OnCollisionExit(other);
            }
            catch (Exception ex)
            {
                script.Enabled = false;
                Log.Error($"Script {script.GetType().Name} on '{self.Name}' failed and was disabled: {ex.Message}");
                Console.Error.WriteLine(ex.StackTrace);
            }
        }
        if (enter && !trigger) self.OnCollision?.Invoke(self, other, normal);
    }

    // ---- bodies ------------------------------------------------------------------------------------

    /// <summary>The simulated body of <paramref name="obj"/>, or null if it has none.</summary>
    internal Collider? BodyOf(GameObject obj) => _bodyByObject.GetValueOrDefault(obj);

    internal Collider AddBody(Rigidbody owner, GameObject obj, ShapeEntry shape, RigidPose pose, float mass, bool kinematic,
        bool trigger, bool lockRotation, bool continuous, float friction, float bounce)
    {
        var activity = new BodyActivityDescription(trigger ? -1f : 0.03f);
        var collidable = new CollidableDescription(shape.Index, 0.1f,
            continuous ? ContinuousDetection.Continuous(1e-3f, 1e-3f) : ContinuousDetection.Passive);

        BodyDescription description;
        if (kinematic)
        {
            description = BodyDescription.CreateKinematic(pose, collidable, activity);
        }
        else
        {
            var inertia = shape.Inertia!(Math.Max(mass, 0.0001f));
            if (lockRotation || trigger) inertia.InverseInertiaTensor = default;
            description = BodyDescription.CreateDynamic(pose, inertia, collidable, activity);
        }

        var handle = Simulation.Bodies.Add(description);
        var info = new Collider
        {
            Id = _nextId++,
            Object = obj,
            Owner = owner,
            BodyHandle = handle,
            Friction = friction,
            Bounce = bounce,
            IsTrigger = trigger,
            Center = shape.Center,
        };
        Set(_bodyInfos, handle.Value, info);
        EnsureCapacity(handle.Value);
        _bodies.Add(info);
        _bodyByObject[obj] = info;
        if (shape.Inertia == null) Animate(info);
        return info;
    }

    internal void RemoveBody(Collider body)
    {
        if (_disposed || !_bodies.Remove(body)) return;
        if (body.Object != null) _bodyByObject.Remove(body.Object);
        Simulation.Bodies.Remove(body.BodyHandle);
        StopAnimating(body);
        _bodyInfos[body.BodyHandle.Value] = null;
        if (_bodies.Count == 0) _scene.ReleasePhysics(this);
    }

    internal BodyReference Reference(Collider body) => Simulation.Bodies.GetBodyReference(body.BodyHandle);

    private void EnsureCapacity(int index)
    {
        if (index < GravityScale.Length) return;
        int size = Math.Max(GravityScale.Length * 2, index + 1);
        Array.Resize(ref GravityScale, size);
        Array.Resize(ref LinearDamping, size);
        Array.Resize(ref AngularDamping, size);
    }

    private static void Set(List<Collider?> list, int index, Collider? value)
    {
        while (list.Count <= index) list.Add(null);
        list[index] = value;
    }

    // ---- shapes ------------------------------------------------------------------------------------

    private readonly record struct ShapeKey(object Source, CollisionMode Mode, Vector3 Size, bool Dynamic);

    /// <summary>A shape added to the simulation, with where its centre is in the object's own (scaled) space.</summary>
    internal sealed class ShapeEntry
    {
        public TypedIndex Index;
        public NVec3 Center;
        public Func<float, BodyInertia>? Inertia;
    }

    /// <summary>
    /// The shape for <paramref name="obj"/> under its current scale: a box, sphere or capsule fitted to the model's
    /// bounds, the exact triangles (static only), or the convex hull of the model when a Mesh collider is simulated.
    /// Shapes are shared between objects with the same model and scale.
    /// </summary>
    internal ShapeEntry ShapeFor(GameObject obj, bool dynamic)
    {
        var scale = obj.Transform.WorldMatrix.ExtractScale();
        scale = new Vector3(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z));
        var mode = obj.Collision == CollisionMode.None ? CollisionMode.Box : obj.Collision;
        var bounds = obj.Model.Bounds;
        var key = new ShapeKey(obj.Model, mode, scale, dynamic && mode == CollisionMode.Mesh);
        if (_shapes.TryGetValue(key, out var cached)) return cached;

        var extents = bounds.Extents * scale;
        extents = new Vector3(MathF.Max(extents.X, 0.005f), MathF.Max(extents.Y, 0.005f), MathF.Max(extents.Z, 0.005f));
        var center = ToN(bounds.Center * scale);
        var entry = new ShapeEntry { Center = center };

        switch (mode)
        {
            case CollisionMode.Sphere:
            {
                var sphere = new Sphere(MathF.Max(extents.X, MathF.Max(extents.Y, extents.Z)));
                entry.Index = Simulation.Shapes.Add(sphere);
                entry.Inertia = mass => sphere.ComputeInertia(mass);
                break;
            }
            case CollisionMode.Capsule:
            {
                float radius = MathF.Max(extents.X, extents.Z);
                var capsule = new Capsule(radius, MathF.Max(0f, 2f * (extents.Y - radius)));
                entry.Index = Simulation.Shapes.Add(capsule);
                entry.Inertia = mass => capsule.ComputeInertia(mass);
                break;
            }
            case CollisionMode.Mesh when dynamic && TryBuildHull(obj, scale, out var hull, out var hullCenter):
            {
                entry.Center = hullCenter;
                entry.Index = Simulation.Shapes.Add(hull);
                entry.Inertia = mass => hull.ComputeInertia(mass);
                break;
            }
            case CollisionMode.Mesh when !dynamic && TryBuildMesh(obj, scale, out var mesh):
            {
                entry.Center = NVec3.Zero;   // a mesh keeps the model's own origin
                entry.Index = Simulation.Shapes.Add(mesh);
                break;
            }
            default:
            {
                var box = new Box(extents.X * 2f, extents.Y * 2f, extents.Z * 2f);
                entry.Index = Simulation.Shapes.Add(box);
                entry.Inertia = mass => box.ComputeInertia(mass);
                break;
            }
        }
        _shapes[key] = entry;
        return entry;
    }

    private bool TryBuildMesh(GameObject obj, Vector3 scale, out BepuMesh mesh)
    {
        mesh = default;
        return TryBuildMesh(obj.Model.GetMeshBvh(), scale, out mesh);
    }

    private bool TryBuildMesh(TriangleBvh bvh, Vector3 scale, out BepuMesh mesh)
    {
        mesh = default;
        if (bvh.TriangleCount == 0) return false;
        _pool.Take<Triangle>(bvh.TriangleCount, out var triangles);
        for (int i = 0; i < bvh.TriangleCount; i++)
        {
            var (a, b, c) = bvh.Triangle(i);
            triangles[i] = new Triangle(ToN(a), ToN(c), ToN(b));   // Bepu's front side is the clockwise one: the engine's CCW faces must be flipped
        }
        mesh = new BepuMesh(triangles, ToN(scale), _pool);
        return true;
    }

    private bool TryBuildHull(GameObject obj, Vector3 scale, out ConvexHull hull, out NVec3 center)
    {
        hull = default;
        center = default;
        var bvh = obj.Model.GetMeshBvh();
        if (bvh.TriangleCount < 2) return false;

        // One point per triangle corner, thinned out for dense models: a hull of a few hundred points is plenty.
        int stride = Math.Max(1, bvh.TriangleCount * 3 / 1500);
        var points = new List<NVec3>();
        for (int i = 0; i < bvh.TriangleCount; i++)
        {
            var (a, b, c) = bvh.Triangle(i);
            if (i % stride == 0) { points.Add(ToN(a * scale)); points.Add(ToN(b * scale)); points.Add(ToN(c * scale)); }
        }
        try
        {
            ConvexHullHelper.CreateShape(points.ToArray(), _pool, out center, out hull);
            return true;
        }
        catch (Exception)
        {
            return false;   // a flat or degenerate model has no volume: the caller falls back to its bounding box
        }
    }

    // ---- the static world ----------------------------------------------------------------------------

    /// <summary>
    /// Makes the static colliders match the scene: new solid objects are added, moved ones follow, destroyed, disabled
    /// or no longer solid ones are removed. Cheap when nothing changed (one matrix compare per object).
    /// </summary>
    private void SyncStatics()
    {
        _scene.CollectEnabled(_buffer);
        _staleBuffer.Clear();
        foreach (var key in _statics.Keys) _staleBuffer.Add(key);
        var stale = new HashSet<GameObject>(_staleBuffer);

        foreach (var obj in _buffer)
        {
            if (obj.EditorOnly || obj.Collision == CollisionMode.None || obj.Model.Parts.Count == 0) continue;
            if (HasRigidbody(obj)) continue;

            var world = obj.Transform.WorldMatrix;
            if (_statics.TryGetValue(obj, out var existing))
            {
                stale.Remove(obj);
                if (existing.LastWorld == world && existing.Mode == obj.Collision && (existing.Pose == null || existing.Pose == obj.Pose)) continue;
                if (Carry(existing, obj, world)) continue;
                RemoveStatic(obj, existing);
            }
            AddStatic(obj, world);
        }

        foreach (var obj in stale)
        {
            RemoveStatic(obj, _statics[obj]);
        }
    }

    private void RemoveStatic(GameObject obj, Collider collider)
    {
        Simulation.Statics.Remove(collider.StaticHandle);
        StopAnimating(collider);
        _staticInfos[collider.StaticHandle.Value] = null;
        _statics.Remove(obj);
    }

    private void AddStatic(GameObject obj, Matrix4 world)
    {
        var shape = ShapeFor(obj, dynamic: false);
        var rotation = world.ExtractRotation();
        var scale = world.ExtractScale();
        var position = Vector3.TransformPosition(Vector3.Zero, world);
        // Boxes, spheres and capsules sit at the model's bounds centre; meshes at the model's origin.
        if (shape.Center != NVec3.Zero) position += Vector3.Transform(FromN(shape.Center), rotation);

        var pose = new RigidPose(ToN(position), ToN(rotation));
        var handle = Simulation.Statics.Add(new StaticDescription(pose, shape.Index, ContinuousDetection.Passive));
        var info = new Collider
        {
            Id = _nextId++,
            Object = obj,
            StaticHandle = handle,
            IsStatic = true,
            Friction = 0.6f,
            Bounce = 0f,
            LastWorld = world,
            Mode = obj.Collision,
        };
        Set(_staticInfos, handle.Value, info);
        _statics[obj] = info;
        Animate(info);
    }

    // ---- animated meshes -----------------------------------------------------------------------------

    private readonly List<Collider> _animated = new();   // the Mesh colliders whose model has a pose

    /// <summary>How many animated colliders were moved to a new pose so far.</summary>
    internal int PosesFollowed { get; private set; }

    /// <summary>How many of them have a shape of their own.</summary>
    internal int OwnShapes => _animated.Count(c => c.OwnShape != null);

    /// <summary>From now on this collider follows its object's animation, if it is a mesh that has one.</summary>
    private void Animate(Collider collider)
    {
        var obj = collider.Object!;
        if (obj.Collision != CollisionMode.Mesh || obj.Pose is not { } pose || obj.Model.GetMeshBvh().TriangleCount == 0) return;
        collider.Pose = pose;
        collider.Box = obj.Model.Bounds;
        _animated.Add(collider);
    }

    /// <summary>To be called once the collider is out of the simulation: its own shape goes with it.</summary>
    private void StopAnimating(Collider collider)
    {
        if (collider.Pose == null) return;
        _animated.Remove(collider);
        collider.Pose = null;
        if (collider.OwnShape is { } shape) Simulation.Shapes.RemoveAndDispose(shape, _pool);
        collider.OwnShape = null;
    }

    /// <summary>
    /// Moves the animated meshes to their current pose: those <paramref name="asked"/> wants to know about (given the box they
    /// were and are in), or with null those a body is near. The others wait, so a crowd far from everything costs next to nothing.
    /// </summary>
    private void FollowPoses(Func<Aabb, bool>? asked)
    {
        foreach (var collider in _animated)
        {
            int version = collider.Pose!.Solid.Version;
            if (version == collider.PoseVersion) continue;
            var obj = collider.Object!;
            var box = collider.Pose.Solid.Bounds;
            var both = box.Encapsulate(collider.Box).Transformed(obj.Transform.WorldMatrix);   // near where it was counts too: something may still lie there
            if (asked != null ? !asked(both) : !BodyNear(collider, both)) continue;

            FollowPose(collider, obj);
            collider.PoseVersion = version;
            collider.Box = box;
            PosesFollowed++;
            Wake(collider, both);
        }
    }

    /// <summary>
    /// A character that walks: its shape goes along, instead of being made again each frame. False if that is not all that changed.
    /// </summary>
    private bool Carry(Collider collider, GameObject obj, Matrix4 world)
    {
        if (collider.OwnShape is not { } shape || collider.Pose != obj.Pose || collider.Mode != obj.Collision) return false;
        if ((world.ExtractScale() - collider.LastWorld.ExtractScale()).LengthSquared > 1e-10f * world.ExtractScale().LengthSquared) return false;
        Place(collider, shape, world);
        collider.LastWorld = world;
        return true;
    }

    /// <summary>Puts a static mesh in the world with the shape as it is now, and wakes what is around it.</summary>
    private void Place(Collider collider, TypedIndex shape, Matrix4 world)
    {
        var pose = new RigidPose(ToN(Vector3.TransformPosition(Vector3.Zero, world)), ToN(world.ExtractRotation()));
        Simulation.Statics.ApplyDescription(collider.StaticHandle, new StaticDescription(pose, shape, ContinuousDetection.Passive));
    }

    private void FollowPose(Collider collider, GameObject obj)
    {
        var tree = obj.SolidMesh;
        if (collider.OwnShape is not { } shape)
        {
            // Until now it shared the shape of the rest pose with every object of the same model
            var scale = obj.Transform.WorldMatrix.ExtractScale();
            TryBuildMesh(tree, new Vector3(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z)), out var own);
            shape = Simulation.Shapes.Add(own);
            collider.OwnShape = shape;
            if (collider.IsStatic) Place(collider, shape, obj.Transform.WorldMatrix);
            else Simulation.Bodies.SetShape(collider.BodyHandle, shape);
            return;
        }

        var mesh = Simulation.Shapes.GetShape<BepuMesh>(shape.Index);   // a copy, but of what points to the triangles
        var corners = tree.Corners;
        TriangleBvh.InParallel(tree.TriangleCount, (first, end) =>
        {
            for (int i = first; i < end; i++)
            {
                NVec3 a = TriangleBvh.Fast(ref corners[i * 3]), b = TriangleBvh.Fast(ref corners[i * 3 + 1]), c = TriangleBvh.Fast(ref corners[i * 3 + 2]);
                mesh.Triangles[i] = new Triangle(a, c, b);   // clockwise, as in TryBuildMesh
                var leaf = mesh.Tree.Leaves[i];
                ref var child = ref Unsafe.Add(ref mesh.Tree.Nodes[leaf.NodeIndex].A, leaf.ChildIndex);
                child.Min = NVec3.Min(a, NVec3.Min(b, c));
                child.Max = NVec3.Max(a, NVec3.Max(b, c));
            }
        });
        mesh.Tree.Refit();
        if (collider.IsStatic) Place(collider, shape, obj.Transform.WorldMatrix);
        else Simulation.Bodies.UpdateBounds(collider.BodyHandle);
    }

    private bool BodyNear(Collider collider, Aabb box)
    {
        foreach (var body in _bodies)
        {
            if (body == collider) continue;
            var reference = Reference(body);
            float reach = 0.1f + reference.Velocity.Linear.Length() * FixedDelta * MaxStepsPerFrame;   // where it can get before the next look
            if (BoxOf(reference, reach).Intersects(box)) return true;
        }
        return false;
    }

    /// <summary>What sleeps on an animated mesh has to notice that it moved.</summary>
    private void Wake(Collider collider, Aabb box)
    {
        foreach (var body in _bodies)
        {
            if (body == collider || body.IsTrigger) continue;
            var reference = Reference(body);
            if (!reference.Awake && !reference.Kinematic && BoxOf(reference, 0.05f).Intersects(box)) reference.Awake = true;
        }
    }

    private static Aabb BoxOf(BodyReference body, float grow)
    {
        var bounds = body.BoundingBox;
        return new Aabb(FromN(bounds.Min) - new Vector3(grow), FromN(bounds.Max) + new Vector3(grow));
    }

    private bool HasRigidbody(GameObject obj)
    {
        for (var o = obj; o != null; o = o.Parent)
        {
            if (_bodyByObject.ContainsKey(o)) return true;
            foreach (var script in o.Scripts)
                if (script is Rigidbody) return true;
        }
        return false;
    }

    // ---- bounce --------------------------------------------------------------------------------------

    /// <summary>
    /// The solver makes contacts inelastic; bounciness is added afterwards. A body that came at a surface faster than
    /// 1 m/s is sent back along the contact normal with <c>bounciness * speed</c> (shared by the two bodies by mass).
    /// </summary>
    private void ApplyBounce()
    {
        foreach (var contact in _contacts)
        {
            float bounce = Math.Max(contact.A.Bounce, contact.B.Bounce);
            if (bounce <= 0f || contact.Approach < 1f || contact.A.IsTrigger || contact.B.IsTrigger) continue;
            if (contact.Depth < TouchDepth) continue;

            var n = contact.Normal;   // from A towards B
            var velocityA = VelocityOf(contact.A);
            var velocityB = VelocityOf(contact.B);
            float now = NVec3.Dot(velocityA - velocityB, n);       // > 0 while they still approach
            float wanted = -bounce * contact.Approach;              // the approach speed we want after the bounce
            if (now <= wanted) continue;

            float inverseA = InverseMass(contact.A), inverseB = InverseMass(contact.B);
            float total = inverseA + inverseB;
            if (total <= 0f) continue;
            float delta = wanted - now;
            if (inverseA > 0f) AddVelocity(contact.A, n * (delta * inverseA / total));
            if (inverseB > 0f) AddVelocity(contact.B, -n * (delta * inverseB / total));
        }
    }

    private NVec3 VelocityOf(Collider c) => c.IsStatic ? NVec3.Zero : Reference(c).Velocity.Linear;

    private float InverseMass(Collider c) => c.IsStatic ? 0f : Reference(c).LocalInertia.InverseMass;

    private void AddVelocity(Collider c, NVec3 delta)
    {
        var body = Reference(c);
        body.Velocity.Linear += delta;
        body.Awake = true;
    }

    // ---- queries -------------------------------------------------------------------------------------

    private long _frame, _syncedFrame = -1;

    /// <summary>Static colliders are brought up to date once per frame, the first time a query needs them (or by the frame itself).</summary>
    private void SyncStaticsOncePerFrame()
    {
        if (_syncedFrame == _frame) return;
        _syncedFrame = _frame;
        SyncStatics();
        FollowPoses(null);
    }

    /// <summary>
    /// The closest solid thing along the ray (within <paramref name="maxDistance"/> metres): a simulated body or the static
    /// world, never a trigger. <paramref name="ignore"/> is skipped (the shooter itself).
    /// </summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out PhysicsHit hit, GameObject? ignore = null)
    {
        hit = default;
        if (_disposed || direction.LengthSquared < 1e-12f) return false;
        SyncStaticsOncePerFrame();
        var dir = Vector3.Normalize(direction);
        var ray = new Ray(origin, dir);
        FollowPoses(box => box.IntersectRay(ray, out float near) && near <= maxDistance);
        var handler = new ClosestHit { World = this, T = float.MaxValue, Ignore = ignore };
        Simulation.RayCast(ToN(origin), ToN(dir), maxDistance, ref handler);
        if (handler.Hit?.Object == null) return false;
        hit = new PhysicsHit(handler.Hit.Object, origin + dir * handler.T, FromN(handler.Normal), handler.T);
        return true;
    }

    /// <summary>Like <see cref="Raycast"/> with a fat ray: a sphere of <paramref name="radius"/> swept along <paramref name="direction"/>. The point is where the sphere touched.</summary>
    public bool SphereCast(Vector3 origin, float radius, Vector3 direction, float maxDistance, out PhysicsHit hit, GameObject? ignore = null)
    {
        hit = default;
        if (_disposed || direction.LengthSquared < 1e-12f || radius <= 0f) return false;
        SyncStaticsOncePerFrame();
        var dir = Vector3.Normalize(direction);
        var ray = new Ray(origin, dir);
        var wide = new Vector3(radius);
        FollowPoses(box => new Aabb(box.Min - wide, box.Max + wide).IntersectRay(ray, out float near) && near <= maxDistance);
        var handler = new SweepHandler { World = this, T = float.MaxValue, Ignore = ignore };
        var sphere = new Sphere(radius);
        var pose = new RigidPose(ToN(origin));
        var velocity = new BodyVelocity(ToN(dir));
        Simulation.Sweep(sphere, pose, velocity, maxDistance, _pool, ref handler);
        if (handler.Hit?.Object == null) return false;
        float distance = handler.StartsInside ? 0f : handler.T;
        var normal = handler.StartsInside ? -dir : FromN(handler.Normal);
        var point = handler.StartsInside ? origin : FromN(handler.Location);
        hit = new PhysicsHit(handler.Hit.Object, point, normal, distance);
        return true;
    }

    /// <summary>Every solid object whose collider overlaps the sphere (exact shapes, not just bounding boxes). Triggers are left out.</summary>
    public List<GameObject> OverlapSphere(Vector3 center, float radius, GameObject? ignore = null)
    {
        var found = new List<GameObject>();
        if (_disposed || radius <= 0f) return found;
        SyncStaticsOncePerFrame();
        var around = new Aabb(center - new Vector3(radius), center + new Vector3(radius));
        FollowPoses(box => box.Intersects(around));
        var handler = new OverlapHandler { World = this, Ignore = ignore, Found = found };
        var sphere = new Sphere(radius);
        // A sweep that goes nowhere reports everything the shape starts inside of.
        Simulation.Sweep(sphere, new RigidPose(ToN(center)), new BodyVelocity(NVec3.Zero), 1f, _pool, ref handler);
        return found;
    }

    private bool Allowed(CollidableReference c, GameObject? ignore)
    {
        var info = Info(c);
        return info is { IsTrigger: false } && (ignore == null || info.Object != ignore);
    }

    private struct ClosestHit : IRayHitHandler
    {
        public PhysicsWorld World;
        public GameObject? Ignore;
        public float T;
        public NVec3 Normal;
        public Collider? Hit;

        public bool AllowTest(CollidableReference collidable) => World.Allowed(collidable, Ignore);
        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in NVec3 normal, CollidableReference collidable, int childIndex)
        {
            if (t >= T) return;
            T = t;
            Normal = normal;
            Hit = World.Info(collidable);
            maximumT = t;
        }
    }

    private struct SweepHandler : ISweepHitHandler
    {
        public PhysicsWorld World;
        public GameObject? Ignore;
        public float T;
        public NVec3 Normal, Location;
        public Collider? Hit;
        public bool StartsInside;

        public bool AllowTest(CollidableReference collidable) => World.Allowed(collidable, Ignore);
        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnHit(ref float maximumT, float t, in NVec3 hitLocation, in NVec3 hitNormal, CollidableReference collidable)
        {
            if (StartsInside || t >= T) return;
            T = t;
            Location = hitLocation;
            Normal = hitNormal;
            Hit = World.Info(collidable);
            maximumT = t;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            StartsInside = true;
            Hit = World.Info(collidable);
            maximumT = 0f;
        }
    }

    private struct OverlapHandler : ISweepHitHandler
    {
        public PhysicsWorld World;
        public GameObject? Ignore;
        public List<GameObject> Found;

        public bool AllowTest(CollidableReference collidable) => World.Allowed(collidable, Ignore);
        public bool AllowTest(CollidableReference collidable, int childIndex) => true;
        public void OnHit(ref float maximumT, float t, in NVec3 hitLocation, in NVec3 hitNormal, CollidableReference collidable) { }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            if (World.Info(collidable)?.Object is { } obj && !Found.Contains(obj)) Found.Add(obj);
        }
    }

    internal Collider? Info(CollidableReference c) =>
        c.Mobility == CollidableMobility.Static ? Get(_staticInfos, c.StaticHandle.Value) : Get(_bodyInfos, c.BodyHandle.Value);

    private static Collider? Get(List<Collider?> list, int index) => index >= 0 && index < list.Count ? list[index] : null;

    // ---- narrow phase and integration ------------------------------------------------------------------

    private static long PairKey(Collider a, Collider b) =>
        a.Id < b.Id ? ((long)a.Id << 32) | (uint)b.Id : ((long)b.Id << 32) | (uint)a.Id;

    /// <summary>Contact filtering and materials (friction), and a record of who touches whom for callbacks and bounce.</summary>
    private struct NarrowPhase : INarrowPhaseCallbacks
    {
        private readonly PhysicsWorld _world;
        public NarrowPhase(PhysicsWorld world) => _world = world;

        public void Initialize(Simulation simulation) { }

        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin)
        {
            // Two things that cannot move never touch; a trigger only senses bodies, never the static world.
            if (a.Mobility != CollidableMobility.Dynamic && b.Mobility != CollidableMobility.Dynamic) return false;
            var infoA = _world.Info(a);
            var infoB = _world.Info(b);
            if (infoA == null || infoB == null) return false;
            if ((infoA.IsTrigger && infoB.IsStatic) || (infoB.IsTrigger && infoA.IsStatic)) return false;
            return true;
        }

        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            pairMaterial = default;
            var a = _world.Info(pair.A);
            var b = _world.Info(pair.B);
            if (a == null || b == null) return false;

            // The deepest contact decides the normal; contacts further than a few cm away do not count as touching.
            int deepest = 0;
            float depth = float.MinValue;
            for (int i = 0; i < manifold.Count; i++)
            {
                float d = manifold.GetDepth(ref manifold, i);
                if (d > depth) { depth = d; deepest = i; }
            }
            if (manifold.Count == 0) return !(a.IsTrigger || b.IsTrigger);

            var normal = manifold.GetNormal(ref manifold, deepest);
            var centerA = _world.Center(a);
            var centerB = _world.Center(b);
            if (NVec3.Dot(normal, centerB - centerA) < 0f) normal = -normal;   // always from A towards B

            _world.RecordContact(a, b, normal, depth);

            if (a.IsTrigger || b.IsTrigger) return false;   // sensed, but nothing pushes
            pairMaterial.FrictionCoefficient = (a.Friction + b.Friction) * 0.5f;
            // An animated mesh has no speed the solver knows of: it pushes by being in the way, so let it push fast
            pairMaterial.MaximumRecoveryVelocity = a.OwnShape != null || b.OwnShape != null ? 10f : 2f;
            pairMaterial.SpringSettings = new SpringSettings(30f, 1f);
            return true;
        }

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;

        public void Dispose() { }
    }

    private NVec3 Center(Collider c) => c.IsStatic
        ? Simulation.Statics[c.StaticHandle].Pose.Position
        : Reference(c).Pose.Position;

    private void RecordContact(Collider a, Collider b, NVec3 normal, float depth)
    {
        float approach = NVec3.Dot(VelocityOf(a) - VelocityOf(b), normal);
        _contacts.Add(new Contact(a, b, normal, depth, approach));
        if (depth < TouchDepth) return;
        long key = PairKey(a, b);
        if (_touching.Add(key)) _pairInfo[key] = (a, b, normal);
    }

    /// <summary>Gravity, per-body gravity scale and linear / angular damping, integrated each substep.</summary>
    private struct PoseIntegrator : IPoseIntegratorCallbacks
    {
        private readonly PhysicsWorld _world;
        private Vector3Wide _gravityDt;
        private System.Numerics.Vector<float> _dt;

        public PoseIntegrator(PhysicsWorld world)
        {
            _world = world;
            _gravityDt = default;
            _dt = default;
        }

        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;

        public void Initialize(Simulation simulation) { }

        public void PrepareForIntegration(float dt) { }

        public void IntegrateVelocity(System.Numerics.Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation,
            BodyInertiaWide localInertia, System.Numerics.Vector<int> integrationMask, int workerIndex,
            System.Numerics.Vector<float> dt, ref BodyVelocityWide velocity)
        {
            int lanes = System.Numerics.Vector<float>.Count;
            Span<float> gravity = stackalloc float[lanes];
            Span<float> linear = stackalloc float[lanes];
            Span<float> angular = stackalloc float[lanes];
            var handles = _world.Simulation.Bodies.ActiveSet.IndexToHandle;
            for (int i = 0; i < lanes; i++)
            {
                if (integrationMask[i] == 0) { linear[i] = 1f; angular[i] = 1f; continue; }
                int handle = handles[bodyIndices[i]].Value;
                gravity[i] = _world.GravityScale[handle];
                // Damping is a fraction of the speed lost per second, applied per substep.
                float d = dt[i];
                linear[i] = MathF.Max(0f, 1f - _world.LinearDamping[handle] * d);
                angular[i] = MathF.Max(0f, 1f - _world.AngularDamping[handle] * d);
            }

            var g = new System.Numerics.Vector<float>(gravity);
            var gravityDt = new Vector3Wide
            {
                X = g * (_world.Gravity.X * dt),
                Y = g * (_world.Gravity.Y * dt),
                Z = g * (_world.Gravity.Z * dt),
            };
            velocity.Linear += gravityDt;

            var linearFactor = new System.Numerics.Vector<float>(linear);
            var angularFactor = new System.Numerics.Vector<float>(angular);
            velocity.Linear.X *= linearFactor;
            velocity.Linear.Y *= linearFactor;
            velocity.Linear.Z *= linearFactor;
            velocity.Angular.X *= angularFactor;
            velocity.Angular.Y *= angularFactor;
            velocity.Angular.Z *= angularFactor;
        }
    }

    // ---- conversions ---------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static NVec3 ToN(Vector3 v) => new(v.X, v.Y, v.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector3 FromN(NVec3 v) => new(v.X, v.Y, v.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static NQuat ToN(Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Quaternion FromN(NQuat q) => new(q.X, q.Y, q.Z, q.W);

    // ---- records ---------------------------------------------------------------------------------------

    /// <summary>Everything the callbacks need to know about one collidable (a body or a static).</summary>
    internal sealed class Collider
    {
        public int Id;
        public GameObject? Object;
        public Rigidbody? Owner;
        public BodyHandle BodyHandle;
        public StaticHandle StaticHandle;
        public bool IsStatic;
        public bool IsTrigger;
        public float Friction = 0.6f;
        public float Bounce;
        public NVec3 Center;
        public Matrix4 LastWorld;
        public CollisionMode Mode;

        // For a mesh that follows an animation (see FollowPoses)
        public SkeletonPose? Pose;
        public int PoseVersion;        // the one its shape is in; 0 = the rest pose
        public TypedIndex? OwnShape;   // null while it shares the one of the rest pose
        public Aabb Box;               // around that shape, in the model's own space
    }

    private readonly record struct Contact(Collider A, Collider B, NVec3 Normal, float Depth, float Approach);

    private readonly record struct PhysicsEvent(bool Enter, Collider A, Collider B, NVec3 Normal);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Simulation.Dispose();
        _pool.Clear();
    }
}
