namespace SolciteEngine.Core;

/// <summary>What <see cref="NavMesh.Build"/> needs to know about the agents that will walk on the mesh.</summary>
public sealed class NavMeshSettings
{
    /// <summary>Size of one cell of the grid the world is sampled on (metres). Smaller = more exact and slower to bake.</summary>
    public float CellSize = 0.3f;

    /// <summary>The mesh stays this far from walls and ledges (metres).</summary>
    public float AgentRadius = 0.4f;

    /// <summary>Spots with less headroom than this (under a low ceiling, a table...) are not walkable (metres).</summary>
    public float AgentHeight = 1.8f;

    /// <summary>The steepest slope an agent can walk, in degrees.</summary>
    public float MaxSlope = 45f;

    /// <summary>The highest step an agent can climb (metres). Higher ledges are walls.</summary>
    public float StepHeight = 0.4f;

    /// <summary>Largest number of grid columns a bake may use: a bigger world needs a bigger <see cref="CellSize"/>.</summary>
    public int MaxColumns = 4_000_000;

    internal void Validate()
    {
        if (CellSize < 0.02f) throw new ArgumentOutOfRangeException(nameof(CellSize), "CellSize must be at least 0.02.");
        if (AgentRadius < 0f) throw new ArgumentOutOfRangeException(nameof(AgentRadius));
        if (AgentHeight <= 0f) throw new ArgumentOutOfRangeException(nameof(AgentHeight));
        if (MaxSlope is <= 0f or >= 90f) throw new ArgumentOutOfRangeException(nameof(MaxSlope), "MaxSlope must be between 0 and 90 degrees.");
        if (StepHeight < 0f) throw new ArgumentOutOfRangeException(nameof(StepHeight));
    }
}
