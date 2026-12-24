using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>The rigid-body physics (Bepu): bodies fall, rest, stack, bounce, trigger and are pushed from scripts. No window needed.</summary>
public sealed class PhysicsTests
{
    private const float Frame = 1f / 60f;

    static PhysicsTests() => Mesh.Headless = true;   // no graphics context here: meshes keep only their CPU data

    // ---- helpers -----------------------------------------------------------------------------------

    private static Scene NewScene() => new() { Simulate = true };

    /// <summary>A big flat slab whose top is at y = 0.</summary>
    private static GameObject Floor(Scene scene, CollisionMode mode = CollisionMode.Box)
    {
        var floor = new GameObject(Primitives.Cube(1f), 0f, -0.5f, 0f) { Name = "Floor", Collision = mode };
        floor.Scale = new Vector3(40f, 1f, 40f);
        scene.Add(floor);
        return floor;
    }

    private static (GameObject obj, Rigidbody body) Crate(Scene scene, Vector3 position, CollisionMode mode = CollisionMode.Box,
        Action<Rigidbody>? configure = null)
    {
        var obj = new GameObject(Primitives.Cube(1f), position) { Name = "Crate", Collision = mode };
        var body = obj.AddScript<Rigidbody>();
        configure?.Invoke(body);
        scene.Add(obj);
        return (obj, body);
    }

    private static void Run(Scene scene, float seconds, float dt = Frame)
    {
        int frames = (int)MathF.Round(seconds / dt);
        for (int i = 0; i < frames; i++) scene.Update(dt);
    }

    private sealed class Recorder : Script
    {
        public readonly List<string> Events = new();
        public override void OnCollisionEnter(GameObject other, Vector3 normal) => Events.Add("enter:" + other.Name);
        public override void OnCollisionExit(GameObject other) => Events.Add("exit:" + other.Name);
        public override void OnTriggerEnter(GameObject other) => Events.Add("trigger-enter:" + other.Name);
        public override void OnTriggerExit(GameObject other) => Events.Add("trigger-exit:" + other.Name);
    }

    private sealed class FixedCounter : Script
    {
        public int Calls;
        public float Total;
        public override void OnFixedUpdate(float fixedDeltaTime) { Calls++; Total += fixedDeltaTime; }
    }

    // ---- falling and resting -----------------------------------------------------------------------

    [Fact, Trait(Critical.Category, Critical.Value)]
    public void Crate_FallsAndComesToRestOnTheGround()
    {
        var scene = NewScene();
        Floor(scene);
        var (crate, body) = Crate(scene, new Vector3(0f, 5f, 0f));

        Run(scene, 4f);

        Assert.InRange(crate.Position.Y, 0.47f, 0.53f);   // half a metre: its bottom touches y = 0
        Assert.True(body.Velocity.Length < 0.05f);
        Assert.InRange(MathF.Abs(crate.Position.X) + MathF.Abs(crate.Position.Z), 0f, 0.15f);
    }

    [Fact]
    public void FreeFall_FollowsGravity()
    {
        var scene = NewScene();
        var (crate, body) = Crate(scene, new Vector3(0f, 100f, 0f), configure: b => b.Drag = 0f);

        Run(scene, 1f);

        // v = g t, y = y0 - g t² / 2. The body starts in the first frame and the first step comes in the next one,
        // so 59 of the 60 steps ran: a hair under 9.81 m/s and 4.9 m.
        Assert.InRange(body.Velocity.Y, -9.9f, -9.55f);
        Assert.InRange(crate.Position.Y, 94.8f, 95.4f);
    }

    [Fact]
    public void WithoutGravity_ABodyStaysPut()
    {
        var scene = NewScene();
        var (crate, _) = Crate(scene, new Vector3(0f, 3f, 0f), configure: b => b.UseGravity = false);
        Run(scene, 2f);
        Assert.Equal(3f, crate.Position.Y, 3);
    }

    [Fact]
    public void SceneGravity_CanPointAnywhere()
    {
        var scene = NewScene();
        scene.Gravity = new Vector3(5f, 0f, 0f);
        var (crate, _) = Crate(scene, new Vector3(0f, 3f, 0f), configure: b => b.Drag = 0f);
        Run(scene, 1f);
        Assert.True(crate.Position.X > 2f);
        Assert.Equal(3f, crate.Position.Y, 2);
    }

    [Fact]
    public void ThreeCratesStacked_StayStacked()
    {
        var scene = NewScene();
        Floor(scene);
        var crates = new[]
        {
            Crate(scene, new Vector3(0f, 0.5f, 0f)).obj,
            Crate(scene, new Vector3(0f, 1.52f, 0f)).obj,
            Crate(scene, new Vector3(0f, 2.54f, 0f)).obj,
        };

        Run(scene, 5f);

        for (int i = 0; i < 3; i++)
        {
            Assert.InRange(crates[i].Position.Y, 0.5f + i - 0.06f, 0.5f + i + 0.08f);
            Assert.InRange(MathF.Abs(crates[i].Position.X), 0f, 0.05f);
        }
    }

    [Fact]
    public void RestingBody_FallsAsleep()
    {
        var scene = NewScene();
        Floor(scene);
        var (_, body) = Crate(scene, new Vector3(0f, 0.6f, 0f));
        Run(scene, 5f);
        Assert.True(body.IsSleeping);
    }

    // ---- shapes --------------------------------------------------------------------------------------

    [Fact]
    public void Sphere_RestsOnItsRadius()
    {
        var scene = NewScene();
        Floor(scene);
        var ball = new GameObject(Primitives.Sphere(0.5f), 0f, 3f, 0f) { Collision = CollisionMode.Sphere };
        ball.AddScript<Rigidbody>();
        scene.Add(ball);

        Run(scene, 4f);

        Assert.InRange(ball.Position.Y, 0.48f, 0.53f);
    }

    [Fact]
    public void Capsule_StandsUpright()
    {
        var scene = NewScene();
        Floor(scene);
        var capsule = new GameObject(Primitives.Capsule(0.35f, 1.8f), 0f, 3f, 0f) { Collision = CollisionMode.Capsule };
        capsule.AddScript<Rigidbody>(new Rigidbody { LockRotation = true });
        scene.Add(capsule);

        Run(scene, 4f);

        Assert.InRange(capsule.Position.Y, 0.85f, 0.95f);   // half of 1.8 m
        Assert.True(MathF.Abs(capsule.Up.Y) > 0.999f);
    }

    [Fact]
    public void MeshCollider_OnAMovingBody_ActsAsItsConvexHull()
    {
        var scene = NewScene();
        Floor(scene);
        var (crate, _) = Crate(scene, new Vector3(0f, 3f, 0f), CollisionMode.Mesh);

        Run(scene, 4f);

        Assert.InRange(crate.Position.Y, 0.46f, 0.54f);
    }

    [Fact, Trait(Critical.Category, Critical.Value)]
    public void StaticTriangleMesh_StopsFallingBodies()
    {
        var scene = NewScene();
        Floor(scene, CollisionMode.Mesh);
        var (crate, _) = Crate(scene, new Vector3(2f, 4f, -3f));

        Run(scene, 4f);

        Assert.InRange(crate.Position.Y, 0.46f, 0.54f);
    }

    [Fact]
    public void ScaledAndRotatedStatics_AreRespected()
    {
        var scene = NewScene();
        // A wall: 1 m thick slab, scaled 10 x 4 x 1 and turned 90 degrees, so it spans z in [-5, 5] at x = 10
        var wall = new GameObject(Primitives.Cube(1f), 10f, 2f, 0f) { Collision = CollisionMode.Mesh };
        wall.Scale = new Vector3(10f, 4f, 1f);
        wall.EulerAngles = new Vector3(0f, 90f, 0f);
        scene.Add(wall);
        var (crate, body) = Crate(scene, new Vector3(5f, 2f, 0f), configure: b => { b.UseGravity = false; b.Drag = 0f; });
        Run(scene, Frame * 2);   // the body starts

        body.Velocity = new Vector3(6f, 0f, 0f);
        float furthest = 0f;
        for (int i = 0; i < 120; i++)
        {
            scene.Update(Frame);
            furthest = MathF.Max(furthest, crate.Position.X);
        }

        // It reached the wall's face (x = 9.5) with its own half-width to spare, and never got through
        Assert.InRange(furthest, 8.9f, 9.1f);
    }

    // ---- bounce, friction -----------------------------------------------------------------------------

    [Fact]
    public void Bounciness_SendsTheBallBackUp()
    {
        var scene = NewScene();
        Floor(scene);
        var ball = new GameObject(Primitives.Sphere(0.5f), 0f, 5.5f, 0f) { Collision = CollisionMode.Sphere };
        ball.AddScript(new Rigidbody { Bounciness = 0.8f, Drag = 0f });
        scene.Add(ball);

        float landed = float.MaxValue, peak = 0f;
        bool bounced = false;
        for (int i = 0; i < 240; i++)
        {
            scene.Update(Frame);
            float y = ball.Position.Y;
            landed = MathF.Min(landed, y);
            if (landed < 0.6f && !bounced && y > 0.6f) bounced = true;
            if (bounced) peak = MathF.Max(peak, y);
        }

        Assert.True(bounced);
        // Fell 5 m: it left at 0.8 of its speed, so it rises to about 0.8² of the height (3.2 m above the 0.5 rest height)
        Assert.InRange(peak, 2.6f, 4.2f);
    }

    [Fact]
    public void WithoutBounciness_ABallDoesNotBounce()
    {
        var scene = NewScene();
        Floor(scene);
        var ball = new GameObject(Primitives.Sphere(0.5f), 0f, 5.5f, 0f) { Collision = CollisionMode.Sphere };
        ball.AddScript(new Rigidbody { Drag = 0f });
        scene.Add(ball);

        float peakAfterLanding = 0f;
        bool landed = false;
        for (int i = 0; i < 240; i++)
        {
            scene.Update(Frame);
            if (ball.Position.Y < 0.55f) landed = true;
            else if (landed) peakAfterLanding = MathF.Max(peakAfterLanding, ball.Position.Y);
        }
        Assert.True(landed);
        Assert.True(peakAfterLanding < 0.8f, $"it rose to {peakAfterLanding}");
    }

    [Fact]
    public void Friction_DecidesHowFarACrateSlides()
    {
        float Slide(float friction)
        {
            var scene = NewScene();
            Floor(scene);
            var (crate, body) = Crate(scene, new Vector3(0f, 0.5f, 0f), configure: b => b.Friction = friction);
            Run(scene, 0.2f);
            body.Velocity = new Vector3(8f, 0f, 0f);
            Run(scene, 3f);
            return crate.Position.X;
        }

        float ice = Slide(0.02f), rubber = Slide(1f);
        Assert.True(ice > rubber + 5f, $"ice {ice}, rubber {rubber}");
    }

    // ---- pushing -------------------------------------------------------------------------------------

    [Fact]
    public void AddForce_VelocityChange_SetsTheSpeed()
    {
        var scene = NewScene();
        var (_, body) = Crate(scene, new Vector3(0f, 10f, 0f), configure: b => { b.UseGravity = false; b.Drag = 0f; b.Mass = 7f; });
        Run(scene, Frame * 2);

        body.AddForce(new Vector3(3f, 0f, 0f), ForceMode.VelocityChange);
        Run(scene, Frame);

        Assert.Equal(3f, body.Velocity.X, 2);
    }

    [Fact]
    public void AddForce_Impulse_DependsOnMass()
    {
        var scene = NewScene();
        var (_, light) = Crate(scene, new Vector3(0f, 10f, 0f), configure: b => { b.UseGravity = false; b.Drag = 0f; b.Mass = 1f; });
        var (_, heavy) = Crate(scene, new Vector3(5f, 10f, 0f), configure: b => { b.UseGravity = false; b.Drag = 0f; b.Mass = 10f; });
        Run(scene, Frame * 2);

        light.AddForce(Vector3.UnitX * 10f, ForceMode.Impulse);
        heavy.AddForce(Vector3.UnitX * 10f, ForceMode.Impulse);

        Assert.Equal(10f, light.Velocity.X, 2);
        Assert.Equal(1f, heavy.Velocity.X, 2);
    }

    [Fact]
    public void AddForce_Force_AcceleratesOverTime()
    {
        var scene = NewScene();
        var (_, body) = Crate(scene, new Vector3(0f, 10f, 0f), configure: b => { b.UseGravity = false; b.Drag = 0f; b.Mass = 2f; });
        Run(scene, Frame * 2);

        for (int i = 0; i < 60; i++)
        {
            body.AddForce(new Vector3(4f, 0f, 0f));   // 4 N on 2 kg = 2 m/s²
            scene.Update(Frame);
        }
        Assert.InRange(body.Velocity.X, 1.9f, 2.1f);
    }

    [Fact]
    public void AddTorque_SpinsTheBody()
    {
        var scene = NewScene();
        var (crate, body) = Crate(scene, new Vector3(0f, 10f, 0f), configure: b => { b.UseGravity = false; b.AngularDrag = 0f; });
        Run(scene, Frame * 2);

        body.AddTorque(Vector3.UnitY * 2f, ForceMode.VelocityChange);
        Run(scene, 0.5f);

        Assert.True(body.AngularVelocity.Y > 1.5f);
        Assert.True(MathF.Abs(crate.EulerAngles.Y) > 10f);
    }

    [Fact]
    public void FixedUpdate_RunsAtAFixedRate_WhateverTheFrameRate()
    {
        var scene = NewScene();
        var (crate, _) = Crate(scene, new Vector3(0f, 10f, 0f));
        var counter = crate.AddScript<FixedCounter>();

        Run(scene, 2f, dt: 1f / 144f);

        Assert.InRange(counter.Calls, 118, 121);   // 2 s at 60 Hz
        Assert.Equal(PhysicsWorldFixed, counter.Total / counter.Calls, 5);
    }

    private const float PhysicsWorldFixed = 1f / 60f;

    [Fact]
    public void MovementIsInterpolated_OnAFasterScreen()
    {
        var scene = NewScene();
        var (crate, _) = Crate(scene, new Vector3(0f, 100f, 0f));
        Run(scene, 0.2f, dt: 1f / 144f);

        // At 144 fps against a 60 Hz simulation, y must change on (nearly) every frame instead of in steps
        int changes = 0;
        float last = crate.Position.Y;
        for (int i = 0; i < 100; i++)
        {
            scene.Update(1f / 144f);
            if (MathF.Abs(crate.Position.Y - last) > 1e-5f) changes++;
            last = crate.Position.Y;
        }
        Assert.True(changes >= 98, $"{changes} of 100 frames moved");
    }

    // ---- scripts and the transform -------------------------------------------------------------------

    [Fact]
    public void MovingTheTransform_TeleportsTheBody()
    {
        var scene = NewScene();
        Floor(scene);
        var (crate, body) = Crate(scene, new Vector3(0f, 0.5f, 0f), configure: b => b.UseGravity = false);
        Run(scene, 0.5f);

        crate.Position = new Vector3(12f, 4f, -7f);
        Run(scene, 0.5f);

        Assert.InRange(crate.Position.X, 11.9f, 12.1f);
        Assert.InRange(crate.Position.Y, 3.9f, 4.1f);
        Assert.InRange(crate.Position.Z, -7.1f, -6.9f);
        Assert.True(body.Velocity.Length < 0.1f);
    }

    [Fact]
    public void ABodyWithAnOffCentreModel_KeepsItsOriginInPlace()
    {
        var scene = NewScene();
        Floor(scene);
        // A box whose geometry hangs 1 m below the object's origin
        var mesh = Primitives.Cube(1f);
        for (int i = 0; i < mesh.Vertices.Length; i++) mesh.Vertices[i].Position.Y -= 1f;
        mesh.RecalculateBounds();
        var obj = new GameObject(mesh, 0f, 4f, 0f) { Collision = CollisionMode.Box };
        obj.AddScript<Rigidbody>();
        scene.Add(obj);

        Run(scene, 4f);

        // The box's centre rests 0.5 m up, so the origin (1 m above the centre) is at 1.5 m
        Assert.InRange(obj.Position.Y, 1.45f, 1.55f);
    }

    [Fact]
    public void ChildOfAMovedParent_KeepsItsWorldPose()
    {
        var scene = NewScene();
        Floor(scene);
        var parent = new GameObject(Primitives.Cube(0.1f), 100f, 50f, 100f) { Collision = CollisionMode.None };
        scene.Add(parent);
        var crate = new GameObject(Primitives.Cube(1f), 0f, 0f, 0f) { Collision = CollisionMode.Box };
        crate.AddScript<Rigidbody>();
        parent.AddChild(crate);
        crate.Position = new Vector3(-100f, -46f, -100f);   // world (0, 4, 0)

        Run(scene, 4f);

        Assert.InRange(crate.WorldPosition.Y, 0.46f, 0.54f);
        Assert.InRange(crate.WorldPosition.X, -0.05f, 0.05f);
    }

    // ---- events ---------------------------------------------------------------------------------------

    [Fact]
    public void CollisionEnter_AndExit_AreReported_OnBothObjects()
    {
        var scene = NewScene();
        var floor = Floor(scene);
        var floorRecorder = floor.AddScript<Recorder>();
        var (crate, _) = Crate(scene, new Vector3(0f, 2f, 0f));
        var recorder = crate.AddScript<Recorder>();
        Run(scene, 2f);

        Assert.Contains("enter:Floor", recorder.Events);
        Assert.Contains("enter:Crate", floorRecorder.Events);   // statics hear about it too (they have a script)
        Assert.Equal(1, recorder.Events.Count(e => e == "enter:Floor"));

        crate.Position = new Vector3(0f, 8f, 0f);               // lifted away
        Run(scene, 0.1f);
        Assert.Contains("exit:Floor", recorder.Events);
    }

    [Fact]
    public void OnCollisionHook_OfTheObject_IsCalled()
    {
        var scene = NewScene();
        Floor(scene);
        var (crate, _) = Crate(scene, new Vector3(0f, 2f, 0f));
        GameObject? touched = null;
        Vector3 normal = default;
        crate.OnCollision = (_, other, n) => { touched = other; normal = n; };

        Run(scene, 2f);

        Assert.Equal("Floor", touched?.Name);
        Assert.True(MathF.Abs(normal.Y) > 0.9f);
    }

    [Fact]
    public void Trigger_SensesBodies_WithoutStoppingThem()
    {
        var scene = NewScene();
        Floor(scene);
        var zone = new GameObject(Primitives.Cube(1f), 0f, 3f, 0f) { Name = "Zone", Collision = CollisionMode.Box };
        zone.Scale = new Vector3(4f, 2f, 4f);
        zone.AddScript(new Rigidbody { IsTrigger = true });
        var zoneRecorder = zone.AddScript<Recorder>();
        scene.Add(zone);
        var (crate, _) = Crate(scene, new Vector3(0f, 8f, 0f));

        Run(scene, 3f);

        Assert.Contains("trigger-enter:Crate", zoneRecorder.Events);
        Assert.Contains("trigger-exit:Crate", zoneRecorder.Events);
        Assert.InRange(crate.Position.Y, 0.46f, 0.54f);   // it fell through the zone and landed on the floor
        Assert.DoesNotContain(zoneRecorder.Events, e => e.StartsWith("enter:"));
    }

    // ---- kinematic bodies -------------------------------------------------------------------------------

    [Fact]
    public void KinematicPlatform_CarriesABody()
    {
        var scene = NewScene();
        var platform = new GameObject(Primitives.Cube(1f), 0f, -0.5f, 0f) { Name = "Lift", Collision = CollisionMode.Box };
        platform.Scale = new Vector3(6f, 1f, 6f);
        platform.AddScript(new Rigidbody { IsKinematic = true, Friction = 1f });
        scene.Add(platform);
        var (crate, _) = Crate(scene, new Vector3(0f, 0.6f, 0f), configure: b => b.Friction = 1f);
        Run(scene, 1f);

        for (int i = 0; i < 120; i++)
        {
            platform.Position += new Vector3(0f, 2f * Frame, 0f);   // up at 2 m/s
            scene.Update(Frame);
        }

        Assert.InRange(platform.Position.Y, 3.4f, 3.6f);
        Assert.InRange(crate.Position.Y, platform.Position.Y + 0.9f, platform.Position.Y + 1.1f);   // on top: half the lift + half the crate
    }

    [Fact]
    public void KinematicBody_PushesCratesAside_ButIsNeverPushed()
    {
        var scene = NewScene();
        Floor(scene);
        var pusher = new GameObject(Primitives.Cube(1f), -5f, 0.5f, 0f) { Name = "Pusher", Collision = CollisionMode.Box };
        pusher.AddScript(new Rigidbody { IsKinematic = true });
        scene.Add(pusher);
        var (crate, _) = Crate(scene, new Vector3(0f, 0.5f, 0f));
        Run(scene, 0.5f);

        for (int i = 0; i < 180; i++)
        {
            pusher.Position += new Vector3(4f * Frame, 0f, 0f);
            scene.Update(Frame);
        }

        Assert.True(crate.Position.X > 2f, $"the crate was pushed to {crate.Position.X}");
        Assert.InRange(pusher.Position.X, 6.9f, 7.1f);   // it went exactly where it was told
    }

    // ---- joints ----------------------------------------------------------------------------------------

    /// <summary>A door slab (0.1 x 2 x 1) whose hinge is its left edge, 0.5 m from the middle.</summary>
    private static (GameObject door, Rigidbody body) Door(Scene scene, Action<HingeJoint>? configure = null, float angularDrag = 0.2f)
    {
        var door = new GameObject(Primitives.Cube(1f), 0f, 1.1f, 0f) { Name = "Door", Collision = CollisionMode.Box };
        door.Scale = new Vector3(0.1f, 2f, 1f);
        var body = door.AddScript(new Rigidbody { AngularDrag = angularDrag });
        var hinge = door.AddScript(new HingeJoint { Anchor = new Vector3(0f, 0f, -0.5f), Axis = Vector3.UnitY });
        configure?.Invoke(hinge);
        scene.Add(door);
        return (door, body);
    }

    private static Vector3 WorldPoint(GameObject obj, Vector3 local) =>
        obj.Position + Vector3.Transform(local * obj.Scale, obj.Rotation);

    /// <summary>The door's angle around Y in degrees: where its length axis (local Z) points.</summary>
    private static float Yaw(GameObject door)
    {
        var z = Vector3.Transform(Vector3.UnitZ, door.Rotation);
        return MathHelper.RadiansToDegrees(MathF.Atan2(-z.X, z.Z));
    }

    [Fact]
    public void Hinge_KeepsItsPivotInPlace_WhileTheDoorSwings()
    {
        var scene = NewScene();
        Floor(scene);
        var (door, body) = Door(scene);
        Run(scene, 0.2f);
        var pivot = WorldPoint(door, new Vector3(0f, 0f, -0.5f));

        body.AngularVelocity = new Vector3(0f, 4f, 0f);
        float turned = 0f;
        for (int i = 0; i < 120; i++)
        {
            scene.Update(Frame);
            turned = MathF.Max(turned, MathF.Abs(Yaw(door)));
            Assert.True((WorldPoint(door, new Vector3(0f, 0f, -0.5f)) - pivot).Length < 0.06f, $"the pivot drifted at frame {i}");
        }
        Assert.True(turned > 45f, $"the door only turned {turned} degrees");
    }

    [Fact]
    public void Hinge_OnlyTurnsAroundItsAxis()
    {
        var scene = NewScene();
        Floor(scene);
        var (door, body) = Door(scene);
        Run(scene, 0.2f);

        body.AngularVelocity = new Vector3(3f, 4f, 2f);   // spun in every direction
        Run(scene, 1.5f);

        Assert.True(MathF.Abs(door.Up.Y) > 0.99f, "the door tipped over");
    }

    [Fact]
    public void Hinge_Limits_StopTheDoor_BothWays()
    {
        // How far the door gets from where it started, whichever way it is thrown
        float Reach(float spin)
        {
            var scene = NewScene();
            Floor(scene);
            var (door, body) = Door(scene, h => { h.UseLimits = true; h.MinAngle = 0f; h.MaxAngle = 90f; }, angularDrag: 1f);
            Run(scene, 0.2f);
            float start = Yaw(door), furthest = 0f;
            body.AngularVelocity = new Vector3(0f, spin, 0f);
            for (int i = 0; i < 180; i++)
            {
                scene.Update(Frame);
                furthest = MathF.Max(furthest, MathF.Abs(Yaw(door) - start));
            }
            return furthest;
        }

        float one = Reach(12f), other = Reach(-12f);
        // The limits are 0 and 90 degrees from where it was placed: it opens fully one way, and is held shut the other way
        Assert.InRange(MathF.Max(one, other), 85f, 98f);
        Assert.InRange(MathF.Min(one, other), 0f, 12f);
    }

    [Fact]
    public void Hinge_Motor_TurnsTheWheel()
    {
        var scene = NewScene();
        var wheel = new GameObject(Primitives.Cylinder(0.5f, 0.2f, 24), 0f, 5f, 0f) { Collision = CollisionMode.Box };
        var body = wheel.AddScript(new Rigidbody { UseGravity = false, AngularDrag = 0f });
        wheel.AddScript(new HingeJoint { Axis = Vector3.UnitY, UseMotor = true, MotorSpeed = 180f, MotorForce = 1000f });
        scene.Add(wheel);

        Run(scene, 2f);

        Assert.True(MathF.Abs(body.AngularVelocity.Y) is > 2.9f and < 3.4f, $"{body.AngularVelocity}");   // 180 deg/s = pi rad/s
        Assert.InRange(wheel.Position.Y, 4.99f, 5.01f);
    }

    [Fact]
    public void BallJoint_MakesAPendulum()
    {
        var scene = NewScene();
        // A ball 3 m below the point it hangs from, pulled to the side
        var ball = new GameObject(Primitives.Sphere(0.25f), 2f, 2f, 0f) { Collision = CollisionMode.Sphere };
        ball.AddScript(new Rigidbody { Drag = 0f });
        ball.AddScript(new BallJoint { Anchor = new Vector3(-2f, 3f, 0f) });   // the hook is at (0, 5, 0)
        scene.Add(ball);

        var hook = new Vector3(0f, 5f, 0f);
        float lowest = 10f;
        for (int i = 0; i < 240; i++)
        {
            scene.Update(Frame);
            Assert.InRange((ball.Position - hook).Length, 3.4f, 3.8f);   // sqrt(2² + 3²) = 3.6 m of rope, always
            lowest = MathF.Min(lowest, ball.Position.Y);
        }
        Assert.True(lowest < 1.9f, "it never swung down");
    }

    [Fact]
    public void BallJoint_ConnectsTwoBodies_ByName()
    {
        var scene = NewScene();
        Floor(scene);
        var (anchor, _) = Crate(scene, new Vector3(0f, 6f, 0f), configure: b => b.IsKinematic = true);
        anchor.Name = "Ceiling";
        var weight = new GameObject(Primitives.Sphere(0.3f), 1.5f, 6f, 0f) { Name = "Weight", Collision = CollisionMode.Sphere };
        weight.AddScript<Rigidbody>();
        weight.AddScript(new BallJoint { Target = "Ceiling", Anchor = new Vector3(-1.5f, 0f, 0f) });
        scene.Add(weight);

        float lowest = 10f;
        for (int i = 0; i < 180; i++)
        {
            scene.Update(Frame);
            Assert.InRange((weight.Position - anchor.Position).Length, 1.4f, 1.6f);
            lowest = MathF.Min(lowest, weight.Position.Y);
        }
        Assert.True(lowest < 5f, $"it stayed up in the air (lowest point {lowest})");   // swung down towards 4.5
    }

    [Fact]
    public void FixedJoint_WeldsTwoBodies()
    {
        var scene = NewScene();
        Floor(scene);
        var (a, _) = Crate(scene, new Vector3(0f, 3f, 0f));
        a.Name = "Base";
        var (b, _) = Crate(scene, new Vector3(1.2f, 3f, 0f));
        b.AddScript(new FixedJoint { Target = "Base" });

        Run(scene, 3f);

        // Welded, they fell and landed as one piece, still 1.2 m apart
        Assert.InRange(b.Position.X - a.Position.X, 1.0f, 1.4f);
        Assert.InRange(MathF.Abs(b.Position.Y - a.Position.Y), 0f, 0.1f);
        Assert.InRange(a.Position.Y, 0.4f, 0.6f);
    }

    [Fact]
    public void FixedJoint_ToTheWorld_HoldsABodyStill()
    {
        var scene = NewScene();
        var (crate, _) = Crate(scene, new Vector3(0f, 4f, 0f));
        crate.AddScript<FixedJoint>();
        Run(scene, 2f);
        Assert.InRange(crate.Position.Y, 3.95f, 4.05f);
    }

    [Fact]
    public void SpringJoint_StretchesUnderLoad_AndSettles()
    {
        var scene = NewScene();
        var (ceiling, _) = Crate(scene, new Vector3(0f, 8f, 0f), configure: b => b.IsKinematic = true);
        ceiling.Name = "Ceiling";
        var weight = new GameObject(Primitives.Sphere(0.3f), 0f, 5f, 0f) { Collision = CollisionMode.Sphere };
        weight.AddScript(new Rigidbody { Drag = 0f });
        weight.AddScript(new SpringJoint { Target = "Ceiling", Frequency = 2f, Damping = 0.5f });
        scene.Add(weight);

        Run(scene, 12f);

        // Rest length 3 m; it settles g / (2 pi f)^2 = 0.062 m lower
        Assert.InRange(weight.Position.Y, 4.85f, 5.0f);
    }

    [Fact]
    public void Joint_ToAMissingObject_DoesNotCrash_AndKeepsTrying()
    {
        var scene = NewScene();
        var (crate, _) = Crate(scene, new Vector3(0f, 4f, 0f));
        var joint = crate.AddScript(new BallJoint { Target = "Nobody", Anchor = new Vector3(0f, 1f, 0f) });
        Run(scene, 0.5f);
        Assert.False(joint.IsConnected);

        var (late, _) = Crate(scene, new Vector3(0f, 9f, 0f));
        late.Name = "Nobody";
        Run(scene, 0.5f);
        Assert.True(joint.IsConnected);
    }

    [Fact]
    public void DestroyingAJointedBody_IsSafe()
    {
        var scene = NewScene();
        Floor(scene);
        var (a, _) = Crate(scene, new Vector3(-2f, 3f, 0f));
        a.Name = "A";
        var (b, _) = Crate(scene, new Vector3(2f, 3f, 0f));
        b.AddScript(new BallJoint { Target = "A" });
        var (c, _) = Crate(scene, new Vector3(6f, 3f, 0f));
        c.AddScript(new HingeJoint());
        Run(scene, 0.5f);

        a.Destroy();                  // the target goes: b's joint dies with it
        Run(scene, 0.3f);
        var (d, _) = Crate(scene, new Vector3(0f, 6f, 0f));
        d.AddScript(new BallJoint { Anchor = new Vector3(0f, 1f, 0f) });   // a new constraint may reuse the freed handle
        Run(scene, 0.3f);
        b.Destroy();                  // must not remove d's joint by mistake
        c.Destroy();
        Run(scene, 0.5f);

        Assert.InRange(d.Position.Y, 5f, 7f);   // still hanging from its hook
    }

    // ---- settings, saves and prefabs ----------------------------------------------------------------------

    [Fact]
    public void Inspector_ShowsTheSettings_ButNotTheRuntimeState()
    {
        var names = ParameterAccess.Describe(new Rigidbody()).Select(p => p.Name).ToList();

        foreach (var setting in new[] { "Mass", "Drag", "AngularDrag", "Friction", "Bounciness", "UseGravity", "IsKinematic", "IsTrigger", "LockRotation", "FastMoving" })
            Assert.Contains(setting, names);
        foreach (var runtime in new[] { "Velocity", "AngularVelocity", "IsSleeping", "IsSimulated" })
            Assert.DoesNotContain(runtime, names);
    }

    [Fact]
    public void Joints_HaveTextAndVectorSettings_ThatSurviveACopy()
    {
        var names = ParameterAccess.Describe(new HingeJoint()).Select(p => p.Name).ToList();
        foreach (var setting in new[] { "Target", "Anchor", "Axis", "UseLimits", "MinAngle", "MaxAngle", "UseMotor", "MotorSpeed", "MotorForce" })
            Assert.Contains(setting, names);
        Assert.DoesNotContain("IsConnected", names);

        var obj = new GameObject(Primitives.Cube(1f), 0f, 0f, 0f);
        obj.AddScript(new HingeJoint { Target = "Frame", Anchor = new Vector3(0f, 0f, -0.5f), UseLimits = true, MaxAngle = 120f });
        var copy = obj.Clone().GetScript<HingeJoint>()!;
        Assert.Equal("Frame", copy.Target);
        Assert.Equal(new Vector3(0f, 0f, -0.5f), copy.Anchor);
        Assert.Equal(120f, copy.MaxAngle);
        Assert.Equal("Frame", ParameterAccess.Get(copy, "Target"));
    }

    [Fact]
    public void Clone_KeepsTheRigidbodySettings()
    {
        var obj = new GameObject(Primitives.Cube(1f), 0f, 0f, 0f);
        obj.AddScript(new Rigidbody { Mass = 12f, Bounciness = 0.7f, IsKinematic = true, Friction = 0.1f });

        var copy = obj.Clone().GetScript<Rigidbody>()!;

        Assert.Equal(12f, copy.Mass);
        Assert.Equal(0.7f, copy.Bounciness);
        Assert.True(copy.IsKinematic);
        Assert.Equal(0.1f, copy.Friction);
    }

    [Fact]
    public void Collision_CapsuleMode_SurvivesPrefabNames()
    {
        Assert.True(Enum.TryParse<CollisionMode>("Capsule", true, out var mode));
        Assert.Equal(CollisionMode.Capsule, mode);
    }

    // ---- queries and lifecycle ------------------------------------------------------------------------------

    [Fact]
    public void Raycast_HitsBodiesAndTheStaticWorld()
    {
        var scene = NewScene();
        Floor(scene);
        var (crate, _) = Crate(scene, new Vector3(0f, 0.5f, 0f));
        Run(scene, 0.5f);

        Assert.True(scene.Physics!.Raycast(new Vector3(0f, 10f, 0f), -Vector3.UnitY, 50f, out var hit));
        Assert.Same(crate, hit.Object);
        Assert.Equal(9f, hit.Distance, 1);
        Assert.True(hit.Normal.Y > 0.9f);

        Assert.True(scene.Physics.Raycast(new Vector3(8f, 10f, 0f), -Vector3.UnitY, 50f, out hit));
        Assert.Equal("Floor", hit.Object.Name);
        Assert.Equal(10f, hit.Distance, 1);

        Assert.False(scene.Physics.Raycast(new Vector3(0f, 10f, 0f), Vector3.UnitY, 50f, out _));
    }

    [Fact]
    public void Raycast_CanIgnoreTheShooter_AndSkipsTriggers()
    {
        var scene = NewScene();
        Floor(scene);
        var (shooter, _) = Crate(scene, new Vector3(0f, 0.5f, 0f));
        var zone = new GameObject(Primitives.Cube(1f), 0f, 5f, 0f) { Name = "Zone", Collision = CollisionMode.Box };
        zone.Scale = new Vector3(4f, 1f, 4f);
        zone.AddScript(new Rigidbody { IsTrigger = true });
        scene.Add(zone);
        Run(scene, 0.5f);

        // From above, straight down: the zone is invisible to rays, so the first thing is the crate, then (ignoring it) the floor
        Assert.True(scene.PhysicsRaycast(new Vector3(0f, 10f, 0f), -Vector3.UnitY, 50f, out var hit));
        Assert.Same(shooter, hit.Object);
        Assert.True(scene.PhysicsRaycast(new Vector3(0f, 10f, 0f), -Vector3.UnitY, 50f, out hit, ignore: shooter));
        Assert.Equal("Floor", hit.Object.Name);
    }

    [Fact]
    public void SphereCast_StopsWhereTheSphereTouches()
    {
        var scene = NewScene();
        Floor(scene);
        Crate(scene, new Vector3(0f, 0.5f, 0f));
        Run(scene, 0.5f);

        // A 0.25 m sphere dropped from y = 5 onto the crate's top (y = 1): its centre stops at 1.25, 3.75 m down
        Assert.True(scene.PhysicsSphereCast(new Vector3(0f, 5f, 0f), 0.25f, -Vector3.UnitY, 20f, out var hit));
        Assert.Equal(3.75f, hit.Distance, 1);
        Assert.True(hit.Normal.Y > 0.9f);

        // Wide enough to clip the crate's edge, which a thin ray at the same spot misses
        Assert.False(scene.PhysicsRaycast(new Vector3(0.7f, 5f, 0f), -Vector3.UnitY, 3f, out _));
        Assert.True(scene.PhysicsSphereCast(new Vector3(0.7f, 5f, 0f), 0.4f, -Vector3.UnitY, 3.9f, out hit));
        Assert.Equal("Crate", hit.Object.Name);

        Assert.False(scene.PhysicsSphereCast(new Vector3(0f, 5f, 0f), 0.25f, Vector3.UnitY, 20f, out _));
    }

    [Fact]
    public void OverlapSphere_UsesTheRealShapes()
    {
        var scene = NewScene();
        Floor(scene);
        var (near, _) = Crate(scene, new Vector3(0f, 0.5f, 0f));
        var (far, _) = Crate(scene, new Vector3(6f, 0.5f, 0f));
        Run(scene, 0.5f);

        var around = scene.PhysicsOverlapSphere(new Vector3(1.2f, 0.5f, 0f), 0.8f);
        Assert.Contains(near, around);
        Assert.DoesNotContain(far, around);

        // On top of the crate's corner, outside its round bounding sphere but inside the box
        var corner = scene.PhysicsOverlapSphere(new Vector3(0.9f, 1.2f, 0.9f), 0.3f);
        Assert.DoesNotContain(near, corner);
    }

    [Fact]
    public void RemovingTheLastBody_ReleasesTheWorld()
    {
        var scene = NewScene();
        Floor(scene);
        var (crate, _) = Crate(scene, new Vector3(0f, 2f, 0f));
        Run(scene, 0.2f);
        Assert.NotNull(scene.Physics);

        crate.Destroy();

        Assert.Null(scene.Physics);
        Run(scene, 0.2f);   // and the scene keeps running
    }

    [Fact]
    public void DestroyedAndDisabledBodies_LeaveTheSimulation()
    {
        var scene = NewScene();
        Floor(scene);
        var (a, _) = Crate(scene, new Vector3(-3f, 2f, 0f));
        var (b, _) = Crate(scene, new Vector3(3f, 2f, 0f));
        Run(scene, 0.1f);
        Assert.Equal(2, scene.Physics!.BodyCount);

        a.Destroy();
        Run(scene, 0.1f);
        Assert.Equal(1, scene.Physics!.BodyCount);
        Assert.False(b.IsDestroyed);
    }

    [Fact]
    public void SpawningACrateWhileRunning_JoinsTheSimulation()
    {
        var scene = NewScene();
        Floor(scene);
        Crate(scene, new Vector3(5f, 2f, 0f));
        Run(scene, 0.5f);

        var (late, _) = Crate(scene, new Vector3(0f, 6f, 0f));
        Run(scene, 3f);

        Assert.InRange(late.Position.Y, 0.46f, 0.54f);
    }

    [Fact]
    public void ManyBodies_StayStableAndFast()
    {
        var scene = NewScene();
        Floor(scene);
        var crates = new List<GameObject>();
        for (int i = 0; i < 120; i++)
            crates.Add(Crate(scene, new Vector3(i % 6 * 1.2f - 3f, 0.5f + (i / 36) * 1.1f, (i / 6 % 6) * 1.2f - 3f)).obj);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Run(scene, 3f);
        watch.Stop();

        Assert.All(crates, c => Assert.InRange(c.Position.Y, 0.3f, 4f));
        Assert.True(watch.Elapsed.TotalSeconds < 6, $"3 s of 120 crates took {watch.Elapsed.TotalSeconds:0.0} s");
    }

    // ---- animated meshes ---------------------------------------------------------------------------

    /// <summary>
    /// A plank (2 x 0.2 x 1) lying along +X from its hinge at the object's origin, on the bone "Hinge": a gate, a lift, an arm.
    /// <paramref name="cells"/> cuts each side up, for a heavier mesh.
    /// </summary>
    private static Model Plank(int cells = 1, bool shape = false)
    {
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        foreach (var (normal, u) in new[] { (Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitY, Vector3.UnitX), (Vector3.UnitZ, Vector3.UnitX), (-Vector3.UnitZ, Vector3.UnitY) })
        {
            var v = Vector3.Cross(normal, u);
            uint first = (uint)vertices.Count;
            for (int j = 0; j <= cells; j++)
            for (int i = 0; i <= cells; i++)
            {
                var at = normal * 0.5f + u * ((float)i / cells - 0.5f) + v * ((float)j / cells - 0.5f);
                vertices.Add(new Vertex(at * new Vector3(2f, 0.2f, 1f) + Vector3.UnitX, normal, Vector2.Zero));
            }
            for (uint j = 0; j < cells; j++)
            for (uint i = 0; i < cells; i++)
            {
                uint a = first + j * (uint)(cells + 1) + i, d = a + (uint)cells + 1;
                indices.AddRange(new[] { a, a + 1, d + 1, a, d + 1, d });
            }
        }
        var mesh = new Mesh(vertices.ToArray(), indices.ToArray());
        mesh.SetSkin(new MeshSkin(vertices.Select(_ => new VertexSkin { Weights = Vector4.UnitX }).ToArray(), new[] { 1 }, new[] { Matrix4.Identity }));
        if (shape) mesh.SetShapes(new[] { new BlendShape("Raise", 0f, vertices.Select(_ => Vector3.UnitY * 3f).ToArray(), new Vector3[vertices.Count]) });
        var model = Model.FromMesh(mesh);
        model.Skeleton = new Skeleton(new[] { "Root", "Hinge" }, new[] { -1, 0 }, new[] { Matrix4.Identity, Matrix4.Identity });
        return model;
    }

    private static void Turn(GameObject plank, float degrees, Vector3 lift = default) =>
        plank.Pose!.SetLocal(1, Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(degrees)) * Matrix4.CreateTranslation(lift));

    [Fact]
    public void Clicks_MeetTheAnimatedMesh_EvenFarFromItsRestPose()
    {
        var scene = NewScene();
        var plank = new GameObject(Plank(), new Vector3(10f, 0f, 0f)) { Scale = new Vector3(2f) };
        scene.Add(plank);
        Assert.Same(plank.Model.GetMeshBvh(), plank.SolidMesh);   // at rest: the tree all objects share
        Assert.Equal(plank, scene.Raycast(new Vector3(12f, 5f, 0f), -Vector3.UnitY));

        Turn(plank, 90f);   // upright
        Assert.Null(scene.Raycast(new Vector3(12f, 50f, 0f), -Vector3.UnitY));
        Assert.Equal(plank, scene.Raycast(new Vector3(0f, 3f, 0f), Vector3.UnitX, out float distance));
        Assert.Equal(9.8f, distance, 3);

        Turn(plank, 0f, new Vector3(0f, 30f, 0f));   // way out of the box the culling allows for
        Assert.Equal(plank, scene.Raycast(new Vector3(12f, 100f, 0f), -Vector3.UnitY, out distance));
        Assert.Equal(100f - 60.2f, distance, 3);

        Turn(plank, 0f);
        Assert.Same(plank.Model.GetMeshBvh(), plank.SolidMesh);
    }

    [Fact]
    public void EachObjectOfAModel_HasItsOwnPose_AndTheMovedTreeAnswersLikeANewOne()
    {
        var model = Plank(12);
        var one = new GameObject(model, Vector3.Zero);
        var other = new GameObject(model, Vector3.Zero);
        var random = new Random(3);
        for (int pose = 0; pose < 20; pose++)
        {
            float angle = random.NextSingle() * 360f;
            Turn(one, angle);
            var turn = Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(angle));
            var rest = model.GetMeshBvh();
            var corners = new Vector3[rest.TriangleCount * 3];
            for (int t = 0; t < rest.TriangleCount; t++)
            {
                var (a, b, c) = rest.Triangle(t);
                (corners[t * 3], corners[t * 3 + 1], corners[t * 3 + 2]) = (Vector3.TransformPosition(a, turn), Vector3.TransformPosition(b, turn), Vector3.TransformPosition(c, turn));
            }
            var made = TriangleBvh.FromTriangles(corners);
            for (int i = 0; i < 50; i++)
            {
                var from = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f).Normalized() * 5f;
                var to = Vector3.TransformPosition(new Vector3(random.NextSingle() * 2.2f, 0f, random.NextSingle() - 0.5f), turn);
                bool hit = made.Raycast(from, to - from, out float expected);
                Assert.Equal(hit, one.SolidMesh.Raycast(from, to - from, out float got));
                if (hit) Assert.Equal(expected, got, 4);
            }
            foreach (var corner in corners) Assert.True(one.Pose!.Solid.Bounds.Contains(corner));
        }
        Assert.Same(model.GetMeshBvh(), other.SolidMesh);
    }

    [Fact]
    public void ACharacter_WalksThroughAnOpenedGate_AndIsStoppedByAClosedOne()
    {
        var scene = NewScene();
        var gate = new GameObject(Plank(), Vector3.Zero);
        scene.Add(gate);
        MoveResult Fall() => scene.MoveAndSlide(new Vector3(1f, 2f, 0f), new Vector3(0f, -4f, 0f), 0.3f);

        Assert.True(Fall().Grounded);
        Turn(gate, 90f);
        Assert.False(Fall().Collided);
        Assert.Empty(scene.OverlapSphere(new Vector3(1.5f, 0f, 0f), 0.2f));
        Assert.True(scene.MoveAndSlide(new Vector3(-2f, 1f, 0f), new Vector3(4f, 0f, 0f), 0.3f).Position.X < 0f);
        Turn(gate, 0f);
        Assert.True(Fall().Grounded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASleepingCrate_FallsWhenTheAnimatedGateOpens_AndRidesALift(bool kinematic)
    {
        var scene = NewScene();
        Floor(scene);
        var gate = new GameObject(Plank(), new Vector3(0f, 3f, 0f));
        if (kinematic) gate.AddScript<Rigidbody>().IsKinematic = true;
        scene.Add(gate);
        var (crate, _) = Crate(scene, new Vector3(1f, 3.7f, 0f), configure: b => b.LockRotation = true);
        Run(scene, 3f);
        Assert.Equal(3.6f, crate.Position.Y, 1);

        for (int i = 1; i <= 120; i++)   // a lift: 2 m in 2 s
        {
            Turn(gate, 0f, new Vector3(0f, i / 60f, 0f));
            scene.Update(Frame);
        }
        Run(scene, 2f);
        Assert.InRange(crate.Position.Y, 5.5f, 5.7f);

        Assert.True(scene.PhysicsRaycast(new Vector3(0.2f, 9f, 0f), -Vector3.UnitY, 20f, out var hit));
        Assert.Equal(gate, hit.Object);
        Assert.Equal(5.1f, hit.Point.Y, 2);

        Turn(gate, -90f, new Vector3(0f, 2f, 0f));
        Assert.True(scene.PhysicsRaycast(new Vector3(1.8f, 9f, 0f), -Vector3.UnitY, 20f, out hit));   // at once, in the same frame
        Assert.NotEqual(gate, hit.Object);
        Run(scene, 3f);
        Assert.Equal(0.5f, crate.Position.Y, 1);
    }

    [Fact]
    public void AnArmThatSwings_KnocksACrateAway()
    {
        var scene = NewScene();
        Floor(scene);
        var arm = new GameObject(Plank(), new Vector3(0f, 0.6f, 0f));
        arm.RotateX(90f);   // it turns about the vertical
        scene.Add(arm);
        var (crate, _) = Crate(scene, new Vector3(1.2f, 0.5f, 1.2f));
        Run(scene, 0.5f);
        for (int i = 0; i < 60; i++)
        {
            Turn(arm, i * 1.5f);
            scene.Update(Frame);
        }
        Assert.True((crate.Position - new Vector3(1.2f, 0.5f, 1.2f)).Length > 0.3f, $"the crate is at {crate.Position}");
    }

    [Fact]
    public void AWalkingAnimatedObject_TakesItsShapeAlong_AndLeavesNothingBehind()
    {
        var scene = NewScene();
        var walker = new GameObject(Plank(), Vector3.Zero);
        scene.Add(walker);
        Crate(scene, new Vector3(1f, 40f, 0f), configure: b => b.UseGravity = false);
        for (int i = 1; i <= 30; i++)
        {
            Turn(walker, 45f + i);
            walker.Position = new Vector3(i, 0f, 0f);
            scene.Update(Frame);
        }
        Assert.Equal(0, scene.Physics!.OwnShapes);   // nothing near: nothing worked out

        Turn(walker, 90f);
        Assert.True(scene.PhysicsRaycast(new Vector3(25f, 1.5f, 0f), Vector3.UnitX, 100f, out var hit));
        Assert.Equal(29.9f, hit.Point.X, 2);
        walker.Position = new Vector3(35f, 0f, 0f);
        scene.Update(Frame);
        Assert.Equal(1, scene.Physics!.OwnShapes);
        Assert.True(scene.PhysicsRaycast(new Vector3(25f, 1.5f, 0f), Vector3.UnitX, 100f, out hit));
        Assert.Equal(34.9f, hit.Point.X, 2);

        walker.Scale = new Vector3(2f);
        scene.Update(Frame);
        Assert.True(scene.PhysicsRaycast(new Vector3(25f, 3f, 0f), Vector3.UnitX, 100f, out hit));
        Assert.Equal(34.8f, hit.Point.X, 2);
        walker.Destroy();
        scene.Update(Frame);
        Assert.Equal(0, scene.Physics!.OwnShapes);
        Assert.False(scene.PhysicsRaycast(new Vector3(25f, 1.5f, 0f), Vector3.UnitX, 100f, out _));
    }

    [Fact]
    public void AnAnimationThatStandsStill_AndTheWind_CostNothing()
    {
        var scene = NewScene();
        Floor(scene);
        var plank = new GameObject(Plank(), new Vector3(0f, 1f, 0f));
        scene.Add(plank);
        Crate(scene, new Vector3(1f, 1.6f, 0f));
        Turn(plank, 5f);
        Run(scene, 0.2f);
        int followed = scene.Physics!.PosesFollowed;
        Assert.True(followed > 0);
        for (int i = 0; i < 20; i++)
        {
            Turn(plank, 5f);
            plank.Pose!.SetSway(1, Matrix4.CreateRotationX(i * 0.01f));
            plank.Pose!.Update();
            scene.Update(Frame);
        }
        Assert.Equal(followed, scene.Physics!.PosesFollowed);
    }

    [Fact]
    public void BlendShapes_MoveTheColliderToo()
    {
        var scene = NewScene();
        var plank = new GameObject(Plank(shape: true), Vector3.Zero);
        scene.Add(plank);
        Assert.True(plank.Pose!.SetBlendShape("Raise", 0.5f));
        Assert.Equal(plank, scene.Raycast(new Vector3(1f, 5f, 0f), -Vector3.UnitY, out float distance));
        Assert.Equal(5f - 1.6f, distance, 3);
    }

    [Fact]
    public void ABoxCollider_StaysSteady_WhateverTheAnimation()
    {
        var scene = NewScene();
        var body = new GameObject(Plank(), Vector3.Zero) { Collision = CollisionMode.Box };
        scene.Add(body);
        Turn(body, 90f);
        Assert.True(scene.MoveAndSlide(new Vector3(1f, 2f, 0f), new Vector3(0f, -4f, 0f), 0.3f).Grounded);
        Assert.True(scene.PhysicsRaycast(new Vector3(1f, 5f, 0f), -Vector3.UnitY, 10f, out _));
    }

    [Fact]
    public void AMovingMesh_IsFollowedEveryFrame()
    {
        // With a file to write the times to, a heavy mesh; without, one that leaves the CPU to the tests running next to it
        string? file = Environment.GetEnvironmentVariable("SOLCITE_TEST_TIMES");
        bool measure = !string.IsNullOrEmpty(file);
        var scene = NewScene();
        var heavy = new GameObject(Plank(measure ? 70 : 20), Vector3.Zero);   // 58,800 or 4,800 triangles
        scene.Add(heavy);
        Crate(scene, new Vector3(1f, 0.5f, 0f), configure: b => b.IsKinematic = true);
        Turn(heavy, 1f);
        scene.Update(Frame);
        var skin = new System.Diagnostics.Stopwatch();
        var all = new System.Diagnostics.Stopwatch();
        int warm = measure ? 60 : 5, timed = measure ? 60 : 5;   // the runtime optimizes what runs often
        for (int i = 0; i < warm + timed; i++)
        {
            if (i == warm) (skin, all) = (new(), new());
            Turn(heavy, 2f + i % 20);
            all.Start();
            skin.Start();
            _ = heavy.SolidMesh;
            skin.Stop();
            scene.Update(Frame);
            all.Stop();
        }
        Assert.Equal(warm + timed, scene.Physics!.PosesFollowed);   // the crate's body was not there yet in the very first frame
        if (measure)
            File.WriteAllText(file!, $"{heavy.SolidMesh.TriangleCount} triangles: tree {skin.Elapsed.TotalMilliseconds / timed:0.00} ms, with physics {all.Elapsed.TotalMilliseconds / timed:0.00} ms");
    }
}
