using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Scripting;
using SolciteEngine.Utils;

namespace SolciteEngine.Tests;

/// <summary>The navigation mesh: baking from the colliders, paths around obstacles, steps, ceilings and agents. No window needed.</summary>
public sealed class NavMeshTests
{
    static NavMeshTests() => Mesh.Headless = true;

    private static readonly NavMeshSettings Settings = new() { CellSize = 0.25f, AgentRadius = 0.4f, AgentHeight = 1.8f, StepHeight = 0.4f };

    private static GameObject Box(Scene scene, Vector3 center, Vector3 size, string name = "Box")
    {
        var box = new GameObject(Primitives.Cube(1f), center) { Name = name, Collision = CollisionMode.Mesh };
        box.Scale = size;
        scene.Add(box);
        return box;
    }

    /// <summary>A 20 x 20 floor whose top is at y = 0.</summary>
    private static Scene FloorScene()
    {
        var scene = new Scene { Simulate = true };
        Box(scene, new Vector3(0f, -0.5f, 0f), new Vector3(20f, 1f, 20f), "Floor");
        return scene;
    }

    private static float PathLength(IReadOnlyList<Vector3> corners)
    {
        float length = 0f;
        for (int i = 1; i < corners.Count; i++) length += (corners[i] - corners[i - 1]).Length;
        return length;
    }

    /// <summary>Smallest horizontal distance from the path to the box (0 when it goes through).</summary>
    private static float ClearanceFrom(NavPath path, Vector3 center, Vector3 size)
    {
        float best = float.MaxValue;
        for (int i = 1; i < path.Corners.Count; i++)
            for (int k = 0; k <= 200; k++)
            {
                var p = Vector3.Lerp(path.Corners[i - 1], path.Corners[i], k / 200f);
                float dx = MathF.Max(MathF.Abs(p.X - center.X) - size.X * 0.5f, 0f), dz = MathF.Max(MathF.Abs(p.Z - center.Z) - size.Z * 0.5f, 0f);
                best = MathF.Min(best, MathF.Sqrt(dx * dx + dz * dz));
            }
        return best;
    }

    [Fact]
    public void FlatFloor_PathIsAStraightLine()
    {
        var mesh = NavMesh.Build(FloorScene(), Settings);

        var path = mesh.FindPath(new Vector3(-8f, 0f, -6f), new Vector3(7f, 0f, 5f));

        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.Equal(2, path.Corners.Count);
        Assert.InRange(path.Length, 18.5f, 19.2f);   // the straight line is 18.6 m
    }

    [Fact]
    public void Mesh_StaysAgentRadiusAwayFromTheEdge()
    {
        var mesh = NavMesh.Build(FloorScene(), Settings);

        Assert.False(mesh.IsOnMesh(new Vector3(9.9f, 0f, 0f), 0.01f));   // 10 cm from the edge: an agent of radius 0.4 cannot stand there
        Assert.True(mesh.IsOnMesh(new Vector3(9.4f, 0f, 0f), 0.01f));
    }

    [Fact]
    public void Wall_PathGoesAroundIt()
    {
        var scene = FloorScene();
        var wallCenter = new Vector3(0f, 1f, 0f);
        var wallSize = new Vector3(0.4f, 2f, 12f);
        Box(scene, wallCenter, wallSize, "Wall");
        var mesh = NavMesh.Build(scene, Settings);

        var path = mesh.FindPath(new Vector3(-5f, 0f, 0f), new Vector3(5f, 0f, 0f));

        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.True(path.Corners.Count >= 3);                       // it turns at the end of the wall
        Assert.True(path.Length > 10f + 6f);                        // much longer than the 10 m through the wall
        Assert.True(ClearanceFrom(path, wallCenter, wallSize) >= Settings.AgentRadius - 0.1f);
    }

    [Fact]
    public void WallAcrossTheWholeFloor_GoalIsUnreachable_PathEndsAtTheClosestPoint()
    {
        var scene = FloorScene();
        Box(scene, new Vector3(0f, 1f, 0f), new Vector3(0.4f, 2f, 40f), "Wall");
        var mesh = NavMesh.Build(scene, Settings);

        var path = mesh.FindPath(new Vector3(-5f, 0f, 0f), new Vector3(5f, 0f, 0f));

        Assert.Equal(NavPathStatus.Partial, path.Status);
        var end = path.Corners[^1];
        Assert.True(end.X < 0f);                                    // it stays on the start side
        Assert.InRange(end.X, -1.2f, -0.2f);                        // and gets as close to the goal as the wall allows
    }

    [Fact]
    public void LowStep_IsWalkedOver_TallBlockIsNot()
    {
        var scene = FloorScene();
        Box(scene, new Vector3(0f, 0.1f, 0f), new Vector3(2f, 0.2f, 2f), "Kerb");
        Box(scene, new Vector3(5f, 0.5f, 0f), new Vector3(2f, 1f, 2f), "Crate");
        var mesh = NavMesh.Build(scene, Settings);

        Assert.True(mesh.IsOnMesh(new Vector3(0f, 0.2f, 0f), 0.05f));        // on top of the kerb
        Assert.Equal(NavPathStatus.Complete, mesh.FindPath(new Vector3(-4f, 0f, 0f), new Vector3(0f, 0.2f, 0f)).Status);

        Assert.True(mesh.IsOnMesh(new Vector3(5f, 1f, 0f), 0.05f));          // the top of the crate exists...
        Assert.NotEqual(NavPathStatus.Complete, mesh.FindPath(new Vector3(-4f, 0f, 0f), new Vector3(5f, 1f, 0f), 0.3f).Status);   // ...but nobody climbs 1 m
        Assert.False(mesh.IsOnMesh(new Vector3(5f, 0f, 0f), 0.05f));         // and the floor under it is inside the crate
    }

    [Fact]
    public void LowCeiling_IsNotWalkable()
    {
        var scene = FloorScene();
        Box(scene, new Vector3(0f, 1.2f, 0f), new Vector3(4f, 0.2f, 4f), "Low roof");   // underside at 1.1 m: too low for 1.8 m
        var mesh = NavMesh.Build(scene, Settings);

        Assert.False(mesh.IsOnMesh(new Vector3(0f, 0f, 0f), 0.05f));
        Assert.True(mesh.IsOnMesh(new Vector3(-6f, 0f, 0f), 0.05f));
        Assert.True(mesh.IsOnMesh(new Vector3(0f, 1.3f, 0f), 0.05f));        // the roof itself can be walked on
    }

    [Fact]
    public void Ramp_ShallowOneIsWalkable_SteepOneIsNot()
    {
        void Bake(float degrees, out NavMesh mesh)
        {
            var scene = FloorScene();
            var ramp = Box(scene, new Vector3(0f, 0f, 0f), new Vector3(6f, 0.2f, 4f), "Ramp");
            ramp.Rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, MathHelper.DegreesToRadians(degrees));
            mesh = NavMesh.Build(scene, Settings);
        }

        // Turned about Z, the ramp rises towards +X: at x = 2 its top is 2 * tan(angle) + 0.1 / cos(angle) high.
        Bake(20f, out var shallow);
        var up = shallow.FindPath(new Vector3(-5f, 0f, 0f), new Vector3(2f, 0.83f, 0f), 0.3f);
        Assert.Equal(NavPathStatus.Complete, up.Status);
        Assert.InRange(up.Corners[^1].Y, 0.7f, 0.95f);

        Bake(70f, out var steep);
        Assert.False(steep.IsOnMesh(new Vector3(1f, 3.04f, 0f), 0.3f));
    }

    [Fact]
    public void EmptyScene_HasNoMeshAndNoPath()
    {
        var mesh = NavMesh.Build(new Scene { Simulate = true }, Settings);

        Assert.True(mesh.IsEmpty);
        Assert.Equal(NavPathStatus.Failed, mesh.FindPath(Vector3.Zero, Vector3.One).Status);
        Assert.Null(mesh.RandomPoint());
    }

    [Fact]
    public void FarFromTheMesh_PathFails()
    {
        var mesh = NavMesh.Build(FloorScene(), Settings);

        Assert.Equal(NavPathStatus.Failed, mesh.FindPath(new Vector3(0f, 20f, 0f), new Vector3(1f, 0f, 1f)).Status);
        Assert.Equal(NavPathStatus.Failed, mesh.FindPath(new Vector3(0f, 0f, 0f), new Vector3(50f, 0f, 0f)).Status);
    }

    [Fact]
    public void RandomPoints_AreOnTheMesh()
    {
        var mesh = NavMesh.Build(FloorScene(), Settings);
        var random = new Random(1);
        for (int i = 0; i < 50; i++) Assert.True(mesh.IsOnMesh(mesh.RandomPoint(random)!.Value, 0.01f));
    }

    [Fact]
    public void Agent_WalksAroundTheWallToItsDestination()
    {
        var scene = FloorScene();
        Box(scene, new Vector3(0f, 1f, 0f), new Vector3(0.4f, 2f, 12f), "Wall");
        scene.Add(new GameObject(Primitives.Cube(0.01f), 0f, 0f, 0f) { Name = "Navigation", Collision = CollisionMode.None }.WithScript(new NavMeshSurface { CellSize = 0.25f }));
        var agentObject = new GameObject(Primitives.Cube(0.5f), -5f, 0.25f, 0f) { Name = "Agent", Collision = CollisionMode.None };
        var agent = agentObject.AddScript(new NavMeshAgent { Speed = 6f, FootOffset = 0.25f });
        bool arrived = false;
        agent.Arrived += () => arrived = true;
        scene.Add(agentObject);

        scene.Update(1f / 60f);   // the surface bakes when the scene starts
        Assert.NotNull(scene.NavMesh);
        Assert.True(agent.SetDestination(new Vector3(5f, 0f, 0f)));
        Assert.True(agent.HasPath);
        for (int i = 0; i < 60 * 8 && agent.HasPath; i++) scene.Update(1f / 60f);

        Assert.True(arrived);
        Assert.InRange((agentObject.WorldPosition - new Vector3(5f, 0.25f, 0f)).Length, 0f, 0.3f);
    }

    [Fact]
    public void Agent_WithoutANavMesh_CannotSetADestination()
    {
        var scene = new Scene { Simulate = true };
        var agentObject = new GameObject(Primitives.Cube(0.5f), 0f, 0f, 0f) { Collision = CollisionMode.None };
        var agent = agentObject.AddScript<NavMeshAgent>();
        scene.Add(agentObject);

        Assert.False(agent.SetDestination(new Vector3(1f, 0f, 1f)));
        Assert.False(agent.HasPath);
    }
}

internal static class NavTestExtensions
{
    public static GameObject WithScript(this GameObject obj, Script script)
    {
        obj.AddScript(script);
        return obj;
    }
}
