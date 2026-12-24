using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>
/// Walks its object to a destination along the scene's navigation mesh (bake it with a <see cref="NavMeshSurface"/>):
/// around walls, over steps and ramps, never off a ledge. Call <see cref="SetDestination"/> and the agent goes; it turns
/// to face where it walks (like the player, its front is -Z) and stays on the ground the mesh describes. Do not add a
/// <see cref="Rigidbody"/> to an agent: it moves itself.
/// </summary>
public class NavMeshAgent : Script
{
    /// <summary>Walking speed (metres per second).</summary>
    public float Speed = 3.5f;

    /// <summary>How fast it turns (degrees per second).</summary>
    public float TurnSpeed = 540f;

    /// <summary>It counts as arrived this close to the destination (metres).</summary>
    public float StoppingDistance = 0.1f;

    /// <summary>Distance from the object's origin to its feet (a 1.8 m capsule centred on its origin: 0.9).</summary>
    public float FootOffset;

    /// <summary>Turns to face the way it walks.</summary>
    public bool FaceMovement = true;

    private NavPath _path = NavPath.None;
    private int _next;
    private Vector3 _velocity;
    private Vector3 _feet;

    /// <summary>Called when the agent reaches the end of its path.</summary>
    public event Action? Arrived;

    /// <summary>True while it is following a path.</summary>
    public bool HasPath { get; private set; }

    /// <summary>The path it follows (corners from where it was when it set off).</summary>
    public NavPath Path => _path;

    /// <summary>Its current velocity (zero when it has arrived).</summary>
    public Vector3 Velocity => _velocity;

    /// <summary>Distance left along the path (0 when there is none).</summary>
    public float RemainingDistance
    {
        get
        {
            if (!HasPath) return 0f;
            float left = (_path.Corners[_next] - _feet).Length;
            for (int i = _next + 1; i < _path.Corners.Count; i++) left += (_path.Corners[i] - _path.Corners[i - 1]).Length;
            return left;
        }
    }

    /// <summary>
    /// Sends the agent to <paramref name="destination"/>. Returns false (and the agent stays put) if there is no navigation
    /// mesh or the destination is too far from it. When the destination cannot be reached the agent goes as close as it can.
    /// </summary>
    /// <example>
    /// <code>
    /// var agent = Self.GetScript&lt;NavMeshAgent&gt;();
    /// if (!agent.SetDestination(new Vector3(10f, 0f, 5f)))
    ///     Game.Log("no path to the door");
    /// </code>
    /// </example>
    public bool SetDestination(Vector3 destination)
    {
        var mesh = Scene.NavMesh;
        if (mesh == null) return false;
        var path = mesh.FindPath(Feet, destination);
        if (!path.IsValid) return false;
        _path = path;
        _next = path.Corners.Count > 1 ? 1 : 0;
        HasPath = true;
        return true;
    }

    /// <summary>Stops where it is.</summary>
    public void Stop()
    {
        HasPath = false;
        _path = NavPath.None;
        _velocity = Vector3.Zero;
    }

    /// <summary>Puts the agent on the mesh point closest to <paramref name="position"/> (false if none is near).</summary>
    public bool Warp(Vector3 position)
    {
        if (Scene.NavMesh is not { } mesh || !mesh.TryGetNearestPoint(position, out var point, 2f)) return false;
        Stop();
        Place(point);
        return true;
    }

    private Vector3 Feet => Self.WorldPosition - Vector3.UnitY * FootOffset;

    private void Place(Vector3 feet)
    {
        _feet = feet;
        Self.Position = feet + Vector3.UnitY * FootOffset;
    }

    public override void OnStart() => _feet = Feet;

    public override void OnUpdate(float deltaTime)
    {
        _velocity = Vector3.Zero;
        if (!HasPath || deltaTime <= 0f) return;

        _feet = Feet;
        float budget = Speed * deltaTime;
        var position = _feet;
        while (budget > 0f && _next < _path.Corners.Count)
        {
            var target = _path.Corners[_next];
            var toTarget = target - position;
            float distance = toTarget.Length;
            if (distance <= budget)
            {
                position = target;
                budget -= distance;
                _next++;
            }
            else
            {
                position += toTarget / distance * budget;
                budget = 0f;
            }
        }

        var moved = position - _feet;
        _velocity = moved / deltaTime;
        Place(position);

        if (FaceMovement && (moved.X != 0f || moved.Z != 0f))
        {
            var target = Quaternion.FromAxisAngle(Vector3.UnitY, MathF.Atan2(-moved.X, -moved.Z));
            float maxStep = MathHelper.DegreesToRadians(TurnSpeed) * deltaTime;
            float angle = MathF.Acos(Math.Clamp(MathF.Abs(Self.Rotation.X * target.X + Self.Rotation.Y * target.Y + Self.Rotation.Z * target.Z + Self.Rotation.W * target.W), 0f, 1f)) * 2f;
            Self.Rotation = angle <= maxStep ? target : Quaternion.Slerp(Self.Rotation, target, maxStep / angle);
        }

        if (_next >= _path.Corners.Count || (_path.Corners[^1] - position).Length <= StoppingDistance)
        {
            HasPath = false;
            _velocity = Vector3.Zero;
            Arrived?.Invoke();
        }
    }
}
