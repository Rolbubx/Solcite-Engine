using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>
/// Bakes the navigation mesh of the scene when it starts: put it on any object (an empty "Navigation" one is fine), set
/// the size of the agents that will walk, and every <see cref="NavMeshAgent"/> finds its way around. It samples every
/// solid object (anything with a collider, the terrain) except the agents and moving rigid bodies. Call
/// <see cref="Bake"/> again after the level changes (a door that opens, a wall that falls).
/// </summary>
public class NavMeshSurface : Script
{
    /// <summary>Size of one cell of the sampling grid (metres). Smaller = more exact, slower to bake.</summary>
    public float CellSize = 0.3f;

    /// <summary>The mesh stays this far from walls and ledges (metres): the radius of your agents.</summary>
    public float AgentRadius = 0.4f;

    /// <summary>Places with less headroom than this are not walkable (metres): the height of your agents.</summary>
    public float AgentHeight = 1.8f;

    /// <summary>The steepest slope an agent can walk (degrees).</summary>
    public float MaxSlope = 45f;

    /// <summary>The highest step an agent can climb (metres).</summary>
    public float StepHeight = 0.4f;

    /// <summary>Bakes when the scene starts. Turn it off to bake later yourself with <see cref="Bake"/>.</summary>
    public bool BakeOnStart = true;

    /// <summary>Draws the polygons of the mesh (blue lines) so you can see where agents may walk.</summary>
    public bool ShowMesh;

    private GameObject? _outline;

    public override void OnStart()
    {
        if (BakeOnStart) Bake();
    }

    /// <summary>Bakes the mesh now and makes it the scene's (<see cref="Scene.NavMesh"/>). Returns it.</summary>
    public NavMesh Bake()
    {
        var mesh = NavMesh.Build(Scene, new NavMeshSettings
        {
            CellSize = CellSize, AgentRadius = AgentRadius, AgentHeight = AgentHeight, MaxSlope = MaxSlope, StepHeight = StepHeight,
        });
        Scene.NavMesh = mesh;

        _outline?.Destroy();
        _outline = null;
        if (ShowMesh && !mesh.IsEmpty)
        {
            _outline = new GameObject(mesh.CreateDebugMesh(), Vector3.Zero)
            {
                Name = "NavMesh outline", Unlit = true, CastShadow = false, ReceiveShadow = false, Collision = CollisionMode.None, EditorOnly = true,
            };
            Scene.Add(_outline);
        }
        return mesh;
    }

    public override void OnDestroy()
    {
        _outline?.Destroy();
        _outline = null;
    }
}
