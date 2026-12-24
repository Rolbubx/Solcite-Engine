using System.Numerics;
using System.Runtime.InteropServices;

namespace SolciteEngine.Core.Fluid;

/// <summary>
/// The arithmetic behind <see cref="FluidVolume"/>: shallow water on a grid of columns, with several layers per column.
/// Water sits in the cells and flows through the faces between them. Each face keeps its flow from step to step (that is
/// the momentum: waves, sloshing), sped up by the difference in water level and slowed by friction (the "local inertial"
/// form of the shallow water equations: Bates et al. 2010). No cell can give away more than it holds, and what leaves one
/// cell enters its neighbour, so water is neither made nor lost.
/// <para>Cells next to each other in the same layer exchange water in SIMD. Spaces that touch across layers (the top of a
/// ledge and the floor below) are joined by a list of links.</para>
/// </summary>
internal sealed class FluidSolver
{
    /// <summary>The floor of a cell with no space in it, and the ceiling of one open to the sky.</summary>
    public const float Solid = 1e9f;

    /// <summary>Water thinner than this stays where it is, like the film left on wet ground (m).</summary>
    public const float Film = 0.002f;

    private const float WakeDrop = 0.002f;      // difference in level across a border that wakes the tile behind it (m)
    private const float CalmFlow = 0.0002f;     // m²/s
    private const float CalmChange = 0.00005f;  // m/s
    private const int CalmStepsToSleep = 60;
    private const float Courant = 0.6f;         // how much of a cell a wave may cross per substep (the limit is 0.707)
    private const int Batch = 32;               // tiles a thread takes at once

    private struct Link
    {
        public FluidTile TileA, TileB;
        public int A, B;      // cells
        public float Flow;    // m²/s from A to B
    }

    private readonly float _cell;
    private readonly List<FluidTile> _awake = new();
    private readonly List<FluidTile[]> _tiles = new();   // per layer
    private readonly List<Link> _links = new();
    private readonly Dictionary<(int a, int b, int layerA, int layerB), float> _oldFlows = new();
    private readonly Action<FluidTile> _flows, _limits, _applyLimits, _depths;
    private readonly Action<int> _runBatch;
    private Action<FluidTile> _pass;
    private bool _linksDirty;

    // Of the current substep
    private float _dt, _perCell, _accel, _damping, _friction, _depthLimit;

    public FluidSolver(int tilesX, int tilesZ, float cell)
    {
        TilesX = tilesX;
        TilesZ = tilesZ;
        Stride = tilesX * FluidTile.Size + 2;
        Cells = Stride * (tilesZ * FluidTile.Size + 2);
        _cell = cell;
        _flows = Flows;
        _limits = Limits;
        _applyLimits = ApplyLimits;
        _depths = Depths;
        _runBatch = RunBatch;
        _pass = _flows;
        AddLayer();
    }

    public int TilesX { get; }
    public int TilesZ { get; }
    public int Stride { get; }
    public int Cells { get; }
    public List<FluidLayer> Layers { get; } = new();
    public int AwakeTiles => _awake.Count;

    public IReadOnlyList<FluidTile[]> Tiles => _tiles;

    public int Cell(int x, int z) => (z + 1) * Stride + x + 1;

    public FluidTile TileOf(int layer, int x, int z) => _tiles[layer][z / FluidTile.Size * TilesX + x / FluidTile.Size];

    public void AddLayer()
    {
        int layer = Layers.Count;
        Layers.Add(new FluidLayer(Cells));
        var tiles = new FluidTile[TilesX * TilesZ];
        for (int z = 0; z < TilesZ; z++)
        for (int x = 0; x < TilesX; x++)
        {
            var tile = new FluidTile { Layer = layer, Start = Cell(x * FluidTile.Size, z * FluidTile.Size) };
            tiles[z * TilesX + x] = tile;
            if (x > 0) (tile.West = tiles[z * TilesX + x - 1]).East = tile;
            if (z > 0) (tile.North = tiles[(z - 1) * TilesX + x]).South = tile;
        }
        _tiles.Add(tiles);
    }

    public void Wake(FluidTile tile)
    {
        tile.CalmSteps = 0;
        tile.WaterChanged = true;
        if (tile.Awake) return;
        tile.Awake = true;
        _awake.Add(tile);
    }

    /// <summary>Call after the floor or ceiling of a column changed.</summary>
    public void SpacesChanged() => _linksDirty = true;

    // ---- a step ------------------------------------------------------------------------------------

    public void Step(float dt, float gravity, float friction, float damping, int maxSubsteps, bool parallel)
    {
        if (_linksDirty) FindLinks();
        if (_awake.Count == 0) return;
        WakeNeighbours();

        // Waves run faster in deep water: more, shorter substeps. Past the most allowed, deep waves are slowed down instead,
        // which keeps the simulation stable whatever the depth.
        float deepest = 0f;
        foreach (var tile in _awake) deepest = MathF.Max(deepest, tile.Deepest);
        float longest = Courant * _cell / MathF.Sqrt(MathF.Max(gravity * deepest, 1e-6f));
        int substeps = (int)Math.Clamp(MathF.Ceiling(dt / longest), 1f, maxSubsteps);
        _dt = dt / substeps;
        _perCell = _dt / _cell;
        _accel = gravity * _perCell;
        _damping = _dt * damping;
        _friction = _dt * friction;
        float fastest = Courant / _perCell;
        _depthLimit = fastest * fastest / MathF.Max(gravity, 1e-6f);

        parallel &= _awake.Count >= 2 * Batch;   // for fewer, threads cost more than they bring
        for (int i = 0; i < substeps; i++)
        {
            Run(_flows, parallel);
            LinkFlows();
            Run(_limits, parallel);
            LimitLinks();
            Run(_applyLimits, parallel);
            Run(_depths, parallel);
            LinkDepths();
        }

        for (int i = _awake.Count - 1; i >= 0; i--)
        {
            var tile = _awake[i];
            tile.WaterChanged = true;
            bool calm = tile.FastestFlow < CalmFlow && tile.FastestChange < CalmChange;
            tile.CalmSteps = calm ? tile.CalmSteps + 1 : 0;
            if (tile.CalmSteps < CalmStepsToSleep) continue;
            Sleep(tile);
            _awake[i] = _awake[^1];
            _awake.RemoveAt(_awake.Count - 1);
        }
    }

    private void Run(Action<FluidTile> pass, bool parallel)
    {
        _pass = pass;
        int batches = (_awake.Count + Batch - 1) / Batch;
        if (parallel) Parallel.For(0, batches, _runBatch);
        else for (int i = 0; i < batches; i++) RunBatch(i);
    }

    private void RunBatch(int batch)
    {
        int end = Math.Min((batch + 1) * Batch, _awake.Count);
        for (int i = batch * Batch; i < end; i++) _pass(_awake[i]);
    }

    private void Sleep(FluidTile tile)
    {
        tile.Awake = false;
        var layer = Layers[tile.Layer];
        for (int z = 0, row = tile.Start; z < FluidTile.Size; z++, row += Stride)
        {
            Array.Clear(layer.FlowX, row, FluidTile.Size);
            Array.Clear(layer.FlowZ, row, FluidTile.Size);
        }
    }

    // ---- waking up -----------------------------------------------------------------------------------

    /// <summary>
    /// A border with a sleeping tile is closed. If water would cross it, that tile wakes first (the list grows while it is
    /// walked, so this also goes on through the tiles it wakes).
    /// </summary>
    private void WakeNeighbours()
    {
        const int last = FluidTile.Size - 1;
        for (int i = 0; i < _awake.Count; i++)
        {
            var tile = _awake[i];
            if (tile.West is { Awake: false } west && Drops(tile, 0, Stride, -1)) Wake(west);
            if (tile.East is { Awake: false } east && Drops(tile, last, Stride, 1)) Wake(east);
            if (tile.North is { Awake: false } north && Drops(tile, 0, 1, -Stride)) Wake(north);
            if (tile.South is { Awake: false } south && Drops(tile, last * Stride, 1, Stride)) Wake(south);
        }
        foreach (ref var link in CollectionsMarshal.AsSpan(_links))
        {
            if (link.TileA.Awake == link.TileB.Awake) continue;
            if (!Drops(Layers[link.TileA.Layer], link.A, Layers[link.TileB.Layer], link.B)) continue;
            Wake(link.TileA);
            Wake(link.TileB);
        }
    }

    private bool Drops(FluidTile tile, int first, int along, int across)
    {
        var layer = Layers[tile.Layer];
        for (int k = 0, cell = tile.Start + first; k < FluidTile.Size; k++, cell += along)
            if (Drops(layer, cell, layer, cell + across)) return true;
        return false;
    }

    private static bool Drops(FluidLayer a, int cellA, FluidLayer b, int cellB)
    {
        float depth = Opening(a, cellA, b, cellB, out float drop);
        return depth > Film && MathF.Abs(drop) > WakeDrop;
    }

    /// <summary>The depth of water in the opening between two cells, and how far the level drops from a to b.</summary>
    private static float Opening(FluidLayer a, int cellA, FluidLayer b, int cellB, out float drop)
    {
        float bottom = MathF.Max(a.Floor[cellA], b.Floor[cellB]);
        float top = MathF.Min(a.Ceiling[cellA], b.Ceiling[cellB]);
        float levelA = MathF.Max(a.Floor[cellA] + a.Depth[cellA], bottom);
        float levelB = MathF.Max(b.Floor[cellB] + b.Depth[cellB], bottom);
        drop = levelA - levelB;
        return MathF.Min(MathF.Max(levelA, levelB), top) - bottom;
    }

    // ---- links between layers ------------------------------------------------------------------------

    /// <summary>
    /// Lists the links again. Only columns with more than one space can have any. Links that were there keep their flow, or
    /// a waterfall would stop each time something moves anywhere.
    /// </summary>
    private void FindLinks()
    {
        _linksDirty = false;
        _oldFlows.Clear();
        foreach (ref var link in CollectionsMarshal.AsSpan(_links))
        {
            Layers[link.TileA.Layer].LinkOut[link.A] = 0f;
            Layers[link.TileB.Layer].LinkOut[link.B] = 0f;
            if (link.Flow != 0f) _oldFlows[(link.A, link.B, link.TileA.Layer, link.TileB.Layer)] = link.Flow;
        }
        _links.Clear();
        if (Layers.Count == 1) return;

        int nx = TilesX * FluidTile.Size, nz = TilesZ * FluidTile.Size;
        for (int i = 0; i < _tiles[1].Length; i++)
        {
            if (_tiles[1][i].Spaces == 0) continue;
            int x0 = i % TilesX * FluidTile.Size, z0 = i / TilesX * FluidTile.Size;
            for (int z = z0; z < z0 + FluidTile.Size; z++)
            for (int x = x0; x < x0 + FluidTile.Size; x++)
            {
                if (!Several(x, z)) continue;
                if (x > 0) LinkColumns(x - 1, z, x, z);
                if (z > 0) LinkColumns(x, z - 1, x, z);
                // The next column lists the link itself if it has several spaces too
                if (x + 1 < nx && !Several(x + 1, z)) LinkColumns(x, z, x + 1, z);
                if (z + 1 < nz && !Several(x, z + 1)) LinkColumns(x, z, x, z + 1);
            }
        }
    }

    private bool Several(int x, int z) => Layers[1].Floor[Cell(x, z)] < Solid;

    private void LinkColumns(int ax, int az, int bx, int bz)
    {
        int cellA = Cell(ax, az), cellB = Cell(bx, bz);
        for (int i = 0; i < Layers.Count; i++)
        for (int j = 0; j < Layers.Count; j++)
        {
            if (i == j) continue;   // the grid takes care of these
            var a = Layers[i];
            var b = Layers[j];
            if (MathF.Max(a.Floor[cellA], b.Floor[cellB]) >= MathF.Min(a.Ceiling[cellA], b.Ceiling[cellB])) continue;
            _oldFlows.TryGetValue((cellA, cellB, i, j), out float flow);
            _links.Add(new Link { TileA = TileOf(i, ax, az), TileB = TileOf(j, bx, bz), A = cellA, B = cellB, Flow = flow });
        }
    }

    private void LinkFlows()
    {
        var links = CollectionsMarshal.AsSpan(_links);
        foreach (ref var link in links)
        {
            Layers[link.TileA.Layer].LinkOut[link.A] = 0f;
            Layers[link.TileB.Layer].LinkOut[link.B] = 0f;
        }
        foreach (ref var link in links)
        {
            var a = Layers[link.TileA.Layer];
            var b = Layers[link.TileB.Layer];
            float depth = 0f, drop = 0f;
            if (link.TileA.Awake && link.TileB.Awake) depth = Opening(a, link.A, b, link.B, out drop);
            if (depth <= Film)
            {
                link.Flow = 0f;
                continue;
            }
            link.Flow = (link.Flow + _accel * MathF.Min(depth, _depthLimit) * drop) /
                        (1f + _damping + _friction * MathF.Abs(link.Flow) / (depth * depth));
            if (link.Flow > 0f) a.LinkOut[link.A] += link.Flow;
            else b.LinkOut[link.B] -= link.Flow;
        }
    }

    private void LimitLinks()
    {
        foreach (ref var link in CollectionsMarshal.AsSpan(_links))
            if (link.Flow != 0f)
                link.Flow *= link.Flow > 0f ? Layers[link.TileA.Layer].Scale[link.A] : Layers[link.TileB.Layer].Scale[link.B];
    }

    private void LinkDepths()
    {
        foreach (ref var link in CollectionsMarshal.AsSpan(_links))
        {
            if (link.Flow == 0f) continue;
            Add(Layers[link.TileA.Layer], link.TileA, link.A, -link.Flow);
            Add(Layers[link.TileB.Layer], link.TileB, link.B, link.Flow);
        }
    }

    private void Add(FluidLayer layer, FluidTile tile, int cell, float flow)
    {
        float depth = MathF.Max(layer.Depth[cell] + flow * _perCell, 0f);
        layer.Depth[cell] = depth;
        tile.Deepest = MathF.Max(tile.Deepest, depth);
        tile.FastestFlow = MathF.Max(tile.FastestFlow, MathF.Abs(flow));
    }

    // ---- the grid ------------------------------------------------------------------------------------
    // Each pass writes only what its own tile holds and reads what no other tile writes in that pass, so tiles can run on
    // any thread, in any order, with the same result.

    private void Flows(FluidTile tile)
    {
        var layer = Layers[tile.Layer];
        Flows(layer, layer.FlowX, tile.Start, 1);
        Flows(layer, layer.FlowZ, tile.Start, Stride);

        if (tile.West is { Awake: false })
            for (int z = 0, cell = tile.Start; z < FluidTile.Size; z++, cell += Stride) layer.FlowX[cell] = 0f;
        if (tile.North is { Awake: false }) Array.Clear(layer.FlowZ, tile.Start, FluidTile.Size);
    }

    /// <summary>The new flow from the cell <paramref name="back"/> places before each cell into that cell.</summary>
    private void Flows(FluidLayer layer, float[] flows, int start, int back)
    {
        ref float floor = ref MemoryMarshal.GetArrayDataReference(layer.Floor);
        ref float ceiling = ref MemoryMarshal.GetArrayDataReference(layer.Ceiling);
        ref float depth = ref MemoryMarshal.GetArrayDataReference(layer.Depth);
        ref float flow = ref MemoryMarshal.GetArrayDataReference(flows);
        var film = new Vector<float>(Film);
        var accel = new Vector<float>(_accel);
        var limit = new Vector<float>(_depthLimit);
        var friction = new Vector<float>(_friction);
        var slowing = new Vector<float>(1f + _damping);

        for (int z = 0, row = start; z < FluidTile.Size; z++, row += Stride)
        for (int x = 0; x < FluidTile.Size; x += Vector<float>.Count)
        {
            nuint b = (nuint)(row + x), a = (nuint)(row + x - back);
            var floorA = Vector.LoadUnsafe(ref floor, a);
            var floorB = Vector.LoadUnsafe(ref floor, b);
            var bottom = Vector.Max(floorA, floorB);
            var top = Vector.Min(Vector.LoadUnsafe(ref ceiling, a), Vector.LoadUnsafe(ref ceiling, b));
            var levelA = Vector.Max(floorA + Vector.LoadUnsafe(ref depth, a), bottom);
            var levelB = Vector.Max(floorB + Vector.LoadUnsafe(ref depth, b), bottom);
            var open = Vector.Min(Vector.Max(levelA, levelB), top) - bottom;
            var q = Vector.LoadUnsafe(ref flow, b);
            var safe = Vector.Max(open, film);   // no division by zero where it is dry
            var next = (q + accel * Vector.Min(open, limit) * (levelA - levelB)) /
                       (slowing + friction * Vector.Abs(q) / (safe * safe));
            Vector.ConditionalSelect(Vector.GreaterThan(open, film), next, Vector<float>.Zero).StoreUnsafe(ref flow, b);
        }
    }

    private void Limits(FluidTile tile)
    {
        var layer = Layers[tile.Layer];
        ref float depth = ref MemoryMarshal.GetArrayDataReference(layer.Depth);
        ref float flowX = ref MemoryMarshal.GetArrayDataReference(layer.FlowX);
        ref float flowZ = ref MemoryMarshal.GetArrayDataReference(layer.FlowZ);
        ref float linkOut = ref MemoryMarshal.GetArrayDataReference(layer.LinkOut);
        ref float scale = ref MemoryMarshal.GetArrayDataReference(layer.Scale);
        var zero = Vector<float>.Zero;
        var perCell = new Vector<float>(_perCell);
        var tiny = new Vector<float>(1e-20f);

        for (int z = 0, row = tile.Start; z < FluidTile.Size; z++, row += Stride)
        for (int x = 0; x < FluidTile.Size; x += Vector<float>.Count)
        {
            nuint i = (nuint)(row + x);
            var leaving = Vector.Max(-Vector.LoadUnsafe(ref flowX, i), zero) + Vector.Max(Vector.LoadUnsafe(ref flowX, i + 1), zero) +
                          Vector.Max(-Vector.LoadUnsafe(ref flowZ, i), zero) +
                          Vector.Max(Vector.LoadUnsafe(ref flowZ, i + (nuint)Stride), zero) + Vector.LoadUnsafe(ref linkOut, i);
            Vector.Min(Vector<float>.One, Vector.LoadUnsafe(ref depth, i) / Vector.Max(leaving * perCell, tiny)).StoreUnsafe(ref scale, i);
        }
    }

    private void ApplyLimits(FluidTile tile)
    {
        var layer = Layers[tile.Layer];
        ApplyLimits(layer, layer.FlowX, tile.Start, 1);
        ApplyLimits(layer, layer.FlowZ, tile.Start, Stride);
    }

    private void ApplyLimits(FluidLayer layer, float[] flows, int start, int back)
    {
        ref float scale = ref MemoryMarshal.GetArrayDataReference(layer.Scale);
        ref float flow = ref MemoryMarshal.GetArrayDataReference(flows);
        for (int z = 0, row = start; z < FluidTile.Size; z++, row += Stride)
        for (int x = 0; x < FluidTile.Size; x += Vector<float>.Count)
        {
            nuint b = (nuint)(row + x), a = (nuint)(row + x - back);
            var q = Vector.LoadUnsafe(ref flow, b);
            var giver = Vector.ConditionalSelect(Vector.GreaterThan(q, Vector<float>.Zero),
                Vector.LoadUnsafe(ref scale, a), Vector.LoadUnsafe(ref scale, b));
            (q * giver).StoreUnsafe(ref flow, b);
        }
    }

    private void Depths(FluidTile tile)
    {
        var layer = Layers[tile.Layer];
        ref float depth = ref MemoryMarshal.GetArrayDataReference(layer.Depth);
        ref float flowX = ref MemoryMarshal.GetArrayDataReference(layer.FlowX);
        ref float flowZ = ref MemoryMarshal.GetArrayDataReference(layer.FlowZ);
        var perCell = new Vector<float>(_perCell);
        Vector<float> fastest = Vector<float>.Zero, change = Vector<float>.Zero, deepest = Vector<float>.Zero;

        for (int z = 0, row = tile.Start; z < FluidTile.Size; z++, row += Stride)
        for (int x = 0; x < FluidTile.Size; x += Vector<float>.Count)
        {
            nuint i = (nuint)(row + x);
            var west = Vector.LoadUnsafe(ref flowX, i);
            var north = Vector.LoadUnsafe(ref flowZ, i);
            var gain = west - Vector.LoadUnsafe(ref flowX, i + 1) + north - Vector.LoadUnsafe(ref flowZ, i + (nuint)Stride);
            var next = Vector.Max(Vector.LoadUnsafe(ref depth, i) + gain * perCell, Vector<float>.Zero);
            next.StoreUnsafe(ref depth, i);
            fastest = Vector.Max(fastest, Vector.Max(Vector.Abs(west), Vector.Abs(north)));
            change = Vector.Max(change, Vector.Abs(gain));
            deepest = Vector.Max(deepest, next);
        }
        tile.FastestFlow = Largest(fastest);
        tile.FastestChange = Largest(change) / _cell;
        tile.Deepest = Largest(deepest);
    }

    private static float Largest(Vector<float> v)
    {
        float result = v[0];
        for (int i = 1; i < Vector<float>.Count; i++) result = MathF.Max(result, v[i]);
        return result;
    }
}
