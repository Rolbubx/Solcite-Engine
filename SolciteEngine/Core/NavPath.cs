using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>How a path query ended.</summary>
public enum NavPathStatus
{
    /// <summary>No path: there is no navmesh, or the start or the goal is too far from it.</summary>
    Failed,

    /// <summary>The goal cannot be reached: the path leads to the closest point that can.</summary>
    Partial,

    /// <summary>The path reaches the goal.</summary>
    Complete,
}

/// <summary>The result of <see cref="NavMesh.FindPath"/>: the corners to walk through, in order, start first.</summary>
public sealed class NavPath
{
    public static readonly NavPath None = new(NavPathStatus.Failed, Array.Empty<Vector3>());

    public NavPath(NavPathStatus status, IReadOnlyList<Vector3> corners)
    {
        Status = status;
        Corners = corners;
        float length = 0f;
        for (int i = 1; i < corners.Count; i++) length += (corners[i] - corners[i - 1]).Length;
        Length = length;
    }

    public NavPathStatus Status { get; }

    /// <summary>The start, the turns around obstacles, and the end (the goal, or the closest reachable point if <see cref="Status"/> is Partial).</summary>
    public IReadOnlyList<Vector3> Corners { get; }

    /// <summary>Walking distance along the corners (metres).</summary>
    public float Length { get; }

    public bool IsValid => Status != NavPathStatus.Failed && Corners.Count > 0;
}
