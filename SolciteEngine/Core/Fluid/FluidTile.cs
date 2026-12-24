namespace SolciteEngine.Core.Fluid;

/// <summary>
/// A square of <see cref="Size"/> x <see cref="Size"/> cells of one layer: what falls asleep and wakes up as one. Only
/// tiles that are awake are simulated.
/// </summary>
internal sealed class FluidTile
{
    /// <summary>Cells per side. Every SIMD width divides it, so rows need no left-over loop.</summary>
    public const int Size = 16;

    public required int Layer { get; init; }

    /// <summary>Index of its first cell in the arrays of its layer.</summary>
    public required int Start { get; init; }

    // The tiles next to it in the same layer (null at the border of the volume)
    public FluidTile? West, East, North, South;

    public bool Awake;

    /// <summary>How many of its cells have a space (only counted above the first layer: the columns that need links).</summary>
    public int Spaces;

    /// <summary>Steps in a row in which nothing worth simulating happened.</summary>
    public int CalmSteps;

    /// <summary>Its water, or its floors and ceilings, are no longer those the renderer has.</summary>
    public bool WaterChanged = true, SpacesChanged = true;

    // Written by the last step
    public float FastestFlow;     // m²/s through a face
    public float FastestChange;   // m/s of the water level
    public float Deepest;         // m
}

/// <summary>
/// One storey of the volume: at most one open space per column. The arrays have a border of one solid cell all around, so
/// looking at a neighbour never needs a test.
/// </summary>
internal sealed class FluidLayer
{
    public readonly float[] Floor, Ceiling;   // metres above the base of the volume; both Solid where there is no space
    public readonly float[] Depth;            // metres of water. Above the ceiling's height it counts as pressure
    public readonly float[] FlowX, FlowZ;     // m²/s through the cell's west and north face, positive towards +x and +z
    public readonly float[] Scale;            // how much of what wants to leave the cell can (0..1)
    public readonly float[] LinkOut;          // m²/s leaving through links to other layers

    public FluidLayer(int cells)
    {
        Floor = new float[cells];
        Ceiling = new float[cells];
        Array.Fill(Floor, FluidSolver.Solid);
        Array.Fill(Ceiling, FluidSolver.Solid);
        Depth = new float[cells];
        FlowX = new float[cells];
        FlowZ = new float[cells];
        Scale = new float[cells];
        LinkOut = new float[cells];
    }
}
