# Physics

## Solid or not

Every object is solid by default. Set **Collision** in the Inspector:

| Value | Shape |
|---|---|
| `None` | not solid |
| `Box` | the model's bounding box |
| `Sphere` | a ball around the model |
| `Capsule` | upright pill: characters, barrels |
| `Mesh` (default) | the exact triangles |

## Moving a character yourself

`MoveAndSlide` moves an object like a ball, sliding along walls and terrain.

```csharp
public class Walker : Script
{
    private Vector3 _velocity;

    public override void OnUpdate(float dt)
    {
        _velocity.Y -= 9.81f * dt;
        var result = Self.MoveAndSlide(_velocity * dt, radius: 0.5f);
        if (result.Grounded)
        {
            _velocity.Y = 0f;
            if (Game.WasKeyPressed(Keys.Space)) _velocity.Y = 6f;
        }
    }
}
```

## Falling and tumbling: Rigidbody

Add a **Rigidbody** to an object (**Add script**, or **+ > Physics** for a ready crate, ball, capsule or
*Crate pyramid + ball*) and press Play. It falls, stacks, slides and bounces. Everything solid **without** a
Rigidbody is the fixed world. The engine uses [BepuPhysics v2](https://github.com/bepu/bepuphysics2).

![A crate pyramid hit by a ball](images/physics2.png)

A moving body with `Mesh` collision uses the **convex hull** of the model. Triangle meshes are one-sided: use
closed models or a thin `Box` for walls. The selected object's shape is outlined (green for Rigidbody, blue for fixed).

## Rigidbody settings

| Setting | Meaning |
|---|---|
| `Mass` | kilograms |
| `Drag`, `AngularDrag` | air resistance on speed and spin |
| `Friction` | 0 is ice, 1 is rubber (the two surfaces are averaged) |
| `Bounciness` | 0 stops dead, 1 bounces fully (the higher surface wins) |
| `UseGravity` | off for balloons |
| `IsKinematic` | you move it; it pushes others, nothing pushes it (lifts, platforms) |
| `IsTrigger` | a zone that nothing bumps into |
| `LockRotation` | stays upright |
| `FastMoving` | for bullets, so they do not pass through walls |

Gravity for the whole scene is `Scene.Gravity` (9.81 down).

## Pushing from a script

```csharp
public class Jumper : Script
{
    public override void OnUpdate(float dt)
    {
        var body = Self.GetScript<Rigidbody>();
        if (body != null && Game.WasKeyPressed(Keys.Space))
            body.AddForce(Vector3.UnitY * 6f, ForceMode.VelocityChange);
    }
}
```

Also: `body.Velocity`, `body.AngularVelocity`, `AddForceAtPosition`, `AddTorque`, `IsSleeping` (bodies at rest
sleep until hit). `ForceMode` is `Force`, `Impulse`, `Acceleration` or `VelocityChange`.
Setting `Self.Position` **teleports** the body.

## Collision and trigger events

```csharp
public class Zone : Script
{
    public override void OnCollisionEnter(GameObject other, Vector3 normal) => Game.Log($"Hit {other.Name}");
    public override void OnCollisionExit(GameObject other) { }
    public override void OnTriggerEnter(GameObject other) => Game.Log($"{other.Name} came in");
    public override void OnTriggerExit(GameObject other) => Game.Log($"{other.Name} left");
}
```

Triggers only sense other Rigidbodies, not the fixed ground. Physics runs at 60 steps a second and the picture
is smoothed between steps.

## Rays and zones

```csharp
var origin = Self.Position;
var direction = -Vector3.UnitZ;
var hit = Game.PhysicsRaycast(origin, direction, maxDistance: 50f, ignore: Self);   // Object, Point, Normal, Distance
var fat = Game.PhysicsSphereCast(origin, 0.3f, direction, 50f);                     // a ball swept along the ray
var near = Game.PhysicsOverlapSphere(origin, 2f);                                   // exact shapes
```

These skip triggers. `Game.OverlapSphere` is the simpler version without physics.

## Joints

A joint ties the object's Rigidbody to another object (`Target` is its name), or to the world if `Target` is empty.
Put the joint on the object that moves. `Anchor` is the joint point in the object's own space.

| Joint | What it does |
|---|---|
| `HingeJoint` | turns around `Axis` (doors, wheels). `UseLimits`, `MinAngle`, `MaxAngle`, `UseMotor`, `MotorSpeed`, `MotorForce` |
| `BallJoint` | free to turn, stays on the anchor (ropes, wrecking balls) |
| `FixedJoint` | glued |
| `SpringJoint` | a spring: `RestLength`, `Frequency`, `Damping` |

```csharp
Self.AddScript(new HingeJoint { Anchor = new Vector3(-0.5f, 0f, 0f), UseLimits = true, MinAngle = 0f, MaxAngle = 100f });
```

## Your own collision shapes

If your scene's geometry is too detailed, open the gear menu and tick **Use your collisions**. Only the plane you
sculpt and the shapes you add are then solid in the game. Objects with a Rigidbody, or ticked
**Keep with your collisions**, stay solid too.

## Animated objects

See [collisions that follow the animation](Animation.md#collisions-that-follow-the-animation).
