using System.IO.Compression;
using OpenTK.Mathematics;

namespace SolciteEngine.Core.Fluid;

/// <summary>An open space in a column of a <see cref="FluidVolume"/>: from a floor up to a ceiling (world heights).</summary>
public readonly record struct FluidSpan(float Floor, float Ceiling = float.PositiveInfinity);

/// <summary>Pours water into a <see cref="FluidVolume"/> for as long as it is there, or drains it.</summary>
public sealed class FluidSource
{
    /// <summary>Where it is, in the world. The water appears on the floor closest below.</summary>
    public Vector3 Position { get; set; }

    /// <summary>Cubic metres per second (a garden hose is 0.0005, a stream 0.5). Below 0 it drains.</summary>
    public float Rate { get; set; } = 0.1f;

    /// <summary>Radius in metres of the disc it pours over or drains from.</summary>
    public float Radius { get; set; } = 0.5f;

    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Water that really flows: it runs downhill, fills holes, sloshes, pours over ledges and comes to rest level. The amount
/// is always kept: a bucket stays a bucket, and only <see cref="Sources"/>, <see cref="AddWater"/> and
/// <see cref="RemoveWater"/> change it. (For a sea or a lake that only has waves, use <see cref="Water"/>.)
/// <para>The volume is a grid of columns. Each has one or more open spaces one above the other
/// (<see cref="SetColumn"/>), so there can be water on a bridge and under it. The borders of the volume are walls. Where
/// nothing moves the water sleeps, and costs next to nothing.</para>
/// <para>Add it to a scene (<c>scene.Add(new FluidVolume(...))</c>) and it runs with the game, held back by the terrains and
/// solid objects there.</para>
/// </summary>
public sealed class FluidVolume
{
    /// <summary>The fixed time step in seconds (60 Hz).</summary>
    public const float FixedDelta = 1f / 60f;

    /// <summary>The most open spaces a column can have.</summary>
    public const int MaxLayers = 8;

    private const int MaxStepsPerUpdate = 5;

    /// <summary>The most columns on a side that <see cref="Width"/> and <see cref="Depth"/> can be set to (512 m of 25 cm columns).</summary>
    public const int MaxCells = 2048;

    private FluidSolver _solver;
    private Vector3 _center;
    private WaterState? _captured;
    private readonly List<(int x, int z, int layer)> _disc = new();
    private float _accumulator;

    /// <summary>
    /// A volume centred on (<paramref name="x"/>, <paramref name="z"/>), with flat ground at <paramref name="ground"/> and
    /// no water yet. In a scene that is the lowest the water can get, so put it under the terrain. Sizes are in metres, rounded up to whole cells.
    /// </summary>
    public FluidVolume(float x, float ground, float z, float width, float depth, float cellSize = 0.25f)
    {
        if (!(cellSize >= 0.01f)) throw new ArgumentOutOfRangeException(nameof(cellSize), "Cells must be at least 1 cm wide.");
        if (!(width > 0f && depth > 0f)) throw new ArgumentOutOfRangeException(nameof(width), "The volume needs a size.");
        _center = new Vector3(x, ground, z);
        CellsX = Cells(width, cellSize);
        CellsZ = Cells(depth, cellSize);
        _cellSize = cellSize;
        Corner = CornerOf(_center, CellsX, CellsZ, cellSize);
        _solver = Flat();
    }

    private static int Cells(float size, float cellSize) => Math.Max(1, (int)MathF.Ceiling(size / cellSize - 1e-3f));

    private static Vector3 CornerOf(Vector3 center, int cellsX, int cellsZ, float cellSize) =>
        new(center.X - cellsX * cellSize * 0.5f, center.Y, center.Z - cellsZ * cellSize * 0.5f);

    private FluidSolver Flat()
    {
        var solver = new FluidSolver(Tiles(CellsX), Tiles(CellsZ), CellSize);
        for (int z = 0; z < CellsZ; z++) Array.Clear(solver.Layers[0].Floor, solver.Cell(0, z), CellsX);
        return solver;
    }

    private static int Tiles(int cells) => (cells + FluidTile.Size - 1) / FluidTile.Size;

    // ---- settings ------------------------------------------------------------------------------------

    public string Name { get; set; } = "Flowing water";

    /// <summary>Off = it stands still, is not drawn, and nothing in the scene notices it.</summary>
    public bool Enabled { get; set; } = true;

    private float _cellSize;

    /// <summary>
    /// The middle of the volume, at the height of its flat ground. This, <see cref="Width"/>, <see cref="Depth"/> and
    /// <see cref="CellSize"/> say which part of the world is simulated: the water stays where it is in the world when they
    /// change, and what is left outside is gone. The whole volume is worked out again, so do not change them every frame.
    /// </summary>
    public Vector3 Position
    {
        get => _center;
        set => Reshape(value, CellsX, CellsZ, CellSize);
    }

    /// <summary>Metres along x, in whole columns (see <see cref="Position"/>).</summary>
    public float Width
    {
        get => CellsX * CellSize;
        set => Reshape(_center, Cells(Math.Clamp(value, CellSize, MaxCells * CellSize), CellSize), CellsZ, CellSize);
    }

    /// <summary>Metres along z, in whole columns (see <see cref="Position"/>). For the depth of the water: <see cref="GetDepth"/>.</summary>
    public float Depth
    {
        get => CellsZ * CellSize;
        set => Reshape(_center, CellsX, Cells(Math.Clamp(value, CellSize, MaxCells * CellSize), CellSize), CellSize);
    }

    /// <summary>
    /// Width of a column in metres (at least 1 cm). Half as wide shows finer flows, for about eight times the work. The
    /// amount of water is only kept roughly when it changes.
    /// </summary>
    public float CellSize
    {
        get => _cellSize;
        set
        {
            float size = MathF.Max(MathF.Max(value, 0.01f), MathF.Max(Width, Depth) / MaxCells);
            Reshape(_center, Cells(Width, size), Cells(Depth, size), size);
        }
    }

    /// <summary>Place and size in one go (see <see cref="Position"/>).</summary>
    internal void SetBox(Vector3 position, float width, float depth, float cellSize)
    {
        cellSize = MathF.Max(MathF.Max(cellSize, 0.01f), MathF.Max(width, depth) / MaxCells);
        Reshape(position, Cells(MathF.Max(width, cellSize), cellSize), Cells(MathF.Max(depth, cellSize), cellSize), cellSize);
    }

    public int CellsX { get; private set; }
    public int CellsZ { get; private set; }

    /// <summary>The corner with the smallest x and z, at the height of the flat ground.</summary>
    public Vector3 Corner { get; private set; }

    /// <summary>Goes up when the ground must be read from the scene again, everywhere.</summary>
    internal int GroundVersion { get; private set; }

    private void Reshape(Vector3 center, int cellsX, int cellsZ, float cellSize)
    {
        if (!float.IsFinite(center.X + center.Y + center.Z + cellSize)) return;
        if (center == _center && cellsX == CellsX && cellsZ == CellsZ && cellSize == CellSize) return;
        var old = _solver;
        var (oldCorner, oldX, oldZ, oldSize) = (Corner, CellsX, CellsZ, CellSize);
        (_center, CellsX, CellsZ, _cellSize) = (center, cellsX, cellsZ, cellSize);
        Corner = CornerOf(center, cellsX, cellsZ, cellSize);
        _solver = Flat();

        // Every column takes the spaces and the water of the old one that was there
        Span<FluidSpan> spans = stackalloc FluidSpan[MaxLayers];
        Span<float> depths = stackalloc float[MaxLayers];
        for (int z = 0; z < cellsZ; z++)
        for (int x = 0; x < cellsX; x++)
        {
            var middle = ColumnCenter(x, z);
            int ox = (int)MathF.Floor((middle.X - oldCorner.X) / oldSize + 1e-3f), oz = (int)MathF.Floor((middle.Y - oldCorner.Z) / oldSize + 1e-3f);
            if (ox < 0 || oz < 0 || ox >= oldX || oz >= oldZ) continue;
            int from = old.Cell(ox, oz), count = 0;
            bool wet = false;
            foreach (var layer in old.Layers)
            {
                if (layer.Floor[from] >= FluidSolver.Solid) continue;
                float ceiling = layer.Ceiling[from] >= FluidSolver.Solid ? float.PositiveInfinity : layer.Ceiling[from] + oldCorner.Y;
                depths[count] = layer.Depth[from];
                wet |= depths[count] > 0f;
                spans[count++] = new FluidSpan(layer.Floor[from] + oldCorner.Y, ceiling);
            }
            if (!wet && CollideWithScene) continue;   // the ground is read again anyway
            ChangeColumn(x, z, spans[..count]);
            for (int i = 0; i < count; i++)
                if (depths[i] > 0f) AddDepth(x, z, i, depths[i]);
        }
        WaterEdited();
        GroundVersion++;
        _movers.Clear();
    }

    /// <summary>In m/s².</summary>
    public float Gravity { get; set; } = 9.81f;

    /// <summary>How much the ground holds the water back (0 = smooth glass; it matters most in shallow water).</summary>
    public float Friction { get; set; } = 0.01f;

    /// <summary>How fast waves die out in any depth, per second.</summary>
    public float Damping { get; set; } = 0.15f;

    /// <summary>The most substeps per step. Deep water needs more; past this its waves run slower than they should.</summary>
    public int MaxSubsteps { get; set; } = 4;

    /// <summary>Use several threads (the result is the same).</summary>
    public bool Multithreaded { get; set; } = true;

    /// <summary>
    /// The terrains and solid objects of the scene hold the water back (when it is in a scene). Off = only the ground set
    /// with <see cref="SetGround"/> and <see cref="SetColumn"/>.
    /// </summary>
    public bool CollideWithScene { get; set; } = true;

    /// <summary>What pours into the volume and drains it.</summary>
    public List<FluidSource> Sources { get; } = new();

    /// <summary>How much of the volume is being simulated: tiles of 16 x 16 columns that are awake.</summary>
    public int AwakeTiles => _solver.AwakeTiles;

    /// <summary>All the water in m³ (adds up every column: not for every frame).</summary>
    public double TotalVolume
    {
        get
        {
            double sum = 0;
            foreach (var layer in _solver.Layers)
                foreach (float depth in layer.Depth) sum += depth;
            return sum * CellSize * CellSize;
        }
    }

    internal FluidSolver Solver => _solver;

    // ---- look ----------------------------------------------------------------------------------------

    /// <summary>Colour of shallow water (sRGB).</summary>
    public Color4 ShallowColor { get; set; } = new(0.12f, 0.58f, 0.58f, 1f);

    /// <summary>Colour of deep water (sRGB).</summary>
    public Color4 DeepColor { get; set; } = new(0.02f, 0.14f, 0.24f, 1f);

    /// <summary>How fast red, green and blue light are absorbed per metre of depth (red goes first).</summary>
    public Vector3 Absorption { get; set; } = new(0.42f, 0.12f, 0.07f);

    /// <summary>How quickly shallow colour turns into deep colour with depth (per metre).</summary>
    public float DepthColorRate { get; set; } = 0.35f;

    /// <summary>Strength of the fine ripples carried along by the flow.</summary>
    public float RippleStrength { get; set; } = 1f;

    /// <summary>How much the surface bends what is seen through it.</summary>
    public float RefractionStrength { get; set; } = 0.05f;

    /// <summary>How much things that move through the water push it along and make it splash (0 = not at all).</summary>
    public float Interaction { get; set; } = 1f;

    /// <summary>Strength of the net of sunlight that the ripples throw on the ground under the water (0 = none).</summary>
    public float Caustics { get; set; } = 1f;

    /// <summary>Strength of the sparkles where the ripples face the sun (0 = none).</summary>
    public float Sparkle { get; set; } = 1f;

    /// <summary>Amount of foam where the water runs fast, tumbles or falls (0 = none).</summary>
    public float FoamAmount { get; set; } = 1f;

    // ---- time ----------------------------------------------------------------------------------------

    /// <summary>Moves the water on by <paramref name="deltaTime"/> seconds, in fixed steps.</summary>
    public void Update(float deltaTime) => Update(deltaTime, pour: true);

    /// <summary><paramref name="pour"/>: the sources are open (they are closed while the scene is edited).</summary>
    internal void Update(float deltaTime, bool pour)
    {
        _accumulator = MathF.Min(_accumulator + MathF.Max(deltaTime, 0f), MaxStepsPerUpdate * FixedDelta);
        while (_accumulator >= FixedDelta)
        {
            _accumulator -= FixedDelta;
            Step(pour);
        }
    }

    /// <summary>One fixed step of <see cref="FixedDelta"/> seconds.</summary>
    public void Step() => Step(pour: true);

    private void Step(bool pour)
    {
        foreach (var source in Sources)
        {
            if (!pour || !source.Enabled || source.Rate == 0f) continue;
            if (source.Rate > 0f) AddWater(source.Position, source.Rate * FixedDelta, source.Radius);
            else RemoveWater(source.Position, -source.Rate * FixedDelta, source.Radius);
        }
        _solver.Step(FixedDelta, MathF.Max(Gravity, 0f), MathF.Max(Friction, 0f), MathF.Max(Damping, 0f),
            Math.Max(MaxSubsteps, 1), Multithreaded);
    }

    // ---- the ground ------------------------------------------------------------------------------------

    /// <summary>World (x, z) of the middle of a column.</summary>
    public Vector2 ColumnCenter(int x, int z) => new(Corner.X + (x + 0.5f) * CellSize, Corner.Z + (z + 0.5f) * CellSize);

    /// <summary>Sets the ground of every column from its height at world (x, z), open to the sky.</summary>
    public void SetGround(Func<float, float, float> height)
    {
        Span<FluidSpan> span = stackalloc FluidSpan[1];
        for (int z = 0; z < CellsZ; z++)
        for (int x = 0; x < CellsX; x++)
        {
            var center = ColumnCenter(x, z);
            span[0] = new FluidSpan(height(center.X, center.Y));
            ChangeColumn(x, z, span);
        }
        PushAside();
    }

    /// <summary>
    /// Sets the open spaces of a column, from the lowest up (none = solid all the way). The water in it stays if the ground
    /// is still under its surface. If not, it is pushed out to the sides. Only water walled in on every side is lost.
    /// </summary>
    public void SetColumn(int x, int z, ReadOnlySpan<FluidSpan> spans)
    {
        ChangeColumn(x, z, spans);
        PushAside();
    }

    /// <summary><see cref="SetColumn"/> for many columns at once: call <see cref="PushAside"/> after the last one.</summary>
    internal void ChangeColumn(int x, int z, ReadOnlySpan<FluidSpan> spans)
    {
        if (!Inside(x, z)) throw new ArgumentOutOfRangeException(nameof(x), $"There is no column ({x}, {z}).");
        if (spans.Length > MaxLayers) throw new ArgumentException($"A column has at most {MaxLayers} spaces.", nameof(spans));
        for (int i = 0; i < spans.Length; i++)
        {
            if (!float.IsFinite(spans[i].Floor) || !(spans[i].Ceiling > spans[i].Floor))
                throw new ArgumentException("A space needs a floor, and a ceiling above it.", nameof(spans));
            if (i > 0 && spans[i].Floor <= spans[i - 1].Ceiling)
                throw new ArgumentException("Spaces go from the lowest up and must not touch.", nameof(spans));
        }

        while (_solver.Layers.Count < spans.Length) _solver.AddLayer();
        int cell = _solver.Cell(x, z);
        bool changed = false;
        for (int i = 0; i < _solver.Layers.Count; i++)
        {
            var (floor, ceiling) = Local(spans, i);
            changed |= _solver.Layers[i].Floor[cell] != floor || _solver.Layers[i].Ceiling[cell] != ceiling;
        }
        if (!changed) return;

        // Lift the water out, change the column, put it back
        Span<(float floor, float depth)> water = stackalloc (float, float)[MaxLayers];
        int count = 0;
        for (int i = 0; i < _solver.Layers.Count; i++)
        {
            var layer = _solver.Layers[i];
            var tile = _solver.TileOf(i, x, z);
            bool was = layer.Floor[cell] < FluidSolver.Solid;
            if (layer.Depth[cell] > 0f) water[count++] = (layer.Floor[cell], layer.Depth[cell]);
            (layer.Floor[cell], layer.Ceiling[cell]) = Local(spans, i);
            layer.Depth[cell] = 0f;
            bool open = layer.Floor[cell] < FluidSolver.Solid;
            tile.Spaces += (open ? 1 : 0) - (was ? 1 : 0);
            tile.SpacesChanged = true;
            if (open || was) _solver.Wake(tile);
        }
        _solver.SpacesChanged();

        foreach (var (floor, depth) in water[..count])
        {
            int layer = ClosestLayer(x, z, floor + depth * 0.5f);
            if (layer >= 0 && _solver.Layers[layer].Floor[cell] < floor + depth) AddDepth(x, z, layer, depth);
            else _pushed[(x, z)] = _pushed.TryGetValue((x, z), out var more)
                ? (MathF.Max(more.surface, floor + depth), more.depth + depth)
                : (floor + depth, depth);
        }
    }

    private readonly Dictionary<(int x, int z), (float surface, float depth)> _pushed = new();
    private readonly List<(int x, int z)> _patch = new();
    private readonly List<(int x, int z, int layer)> _rim = new();
    private readonly HashSet<(int x, int z)> _rimSeen = new();

    /// <summary>
    /// Spreads the water that lost its place over the open columns around it: everything a crate pushes away rises evenly
    /// around the crate, instead of piling up on one side.
    /// </summary>
    internal void PushAside()
    {
        while (_pushed.Count > 0)
        {
            // Columns that touch give up their water together
            _patch.Clear();
            _rim.Clear();
            _rimSeen.Clear();
            using (var first = _pushed.Keys.GetEnumerator())
            {
                first.MoveNext();
                _patch.Add(first.Current);
            }
            float total = 0f, surface = float.MinValue;
            var waters = new List<(float surface, float depth)>();
            waters.Add(Take(_patch[0]));
            for (int i = 0; i < _patch.Count; i++)
            {
                var (x, z) = _patch[i];
                total += waters[i].depth;
                surface = MathF.Max(surface, waters[i].surface);
                foreach (var side in Sides(x, z))
                {
                    if (_pushed.ContainsKey(side))
                    {
                        _patch.Add(side);
                        waters.Add(Take(side));
                    }
                }
            }
            foreach (var (x, z) in _patch) _rimSeen.Add((x, z));
            foreach (var (x, z) in _patch)
                foreach (var side in Sides(x, z))
                {
                    if (!Inside(side.x, side.z) || !_rimSeen.Add(side)) continue;
                    int layer = ClosestLayer(side.x, side.z, surface);
                    if (layer >= 0 && _solver.Layers[layer].Floor[_solver.Cell(side.x, side.z)] < surface) _rim.Add((side.x, side.z, layer));
                }

            if (_rim.Count > 0)
            {
                foreach (var (x, z, layer) in _rim) AddDepth(x, z, layer, total / _rim.Count);
                continue;
            }
            for (int i = 0; i < _patch.Count; i++)   // nowhere to go: it is carried up, if the column is open at all
            {
                var (x, z) = _patch[i];
                int layer = ClosestLayer(x, z, waters[i].surface);
                if (layer >= 0) AddDepth(x, z, layer, waters[i].depth);
            }
        }
    }

    private (float surface, float depth) Take((int x, int z) column)
    {
        _pushed.Remove(column, out var water);
        return water;
    }

    private static (int x, int z)[] Sides(int x, int z) => new[] { (x - 1, z), (x + 1, z), (x, z - 1), (x, z + 1) };

    private (float floor, float ceiling) Local(ReadOnlySpan<FluidSpan> spans, int layer) =>
        layer >= spans.Length
            ? (FluidSolver.Solid, FluidSolver.Solid)
            : (spans[layer].Floor - Corner.Y, MathF.Min(spans[layer].Ceiling - Corner.Y, FluidSolver.Solid));

    // ---- water in and out --------------------------------------------------------------------------------

    /// <summary>
    /// Pours <paramref name="volume"/> m³ over a disc, onto the floor closest below <paramref name="position"/>. Returns
    /// how much went in: all of it, or 0 if there is no space there.
    /// </summary>
    public float AddWater(Vector3 position, float volume, float radius = 0.5f)
    {
        if (!(volume > 0f)) return 0f;
        FindDisc(position, radius);
        if (_disc.Count == 0) return 0f;
        float depth = volume / (_disc.Count * CellSize * CellSize);
        foreach (var (x, z, layer) in _disc) AddDepth(x, z, layer, depth);
        WaterEdited();
        return volume;
    }

    /// <summary>Takes up to <paramref name="volume"/> m³ out of a disc. Returns how much there was to take.</summary>
    public float RemoveWater(Vector3 position, float volume, float radius = 0.5f)
    {
        if (!(volume > 0f)) return 0f;
        FindDisc(position, radius);
        float area = CellSize * CellSize, there = 0f;
        foreach (var (x, z, layer) in _disc) there += _solver.Layers[layer].Depth[_solver.Cell(x, z)] * area;
        if (there <= 0f) return 0f;
        float part = MathF.Min(volume / there, 1f);
        foreach (var (x, z, layer) in _disc)
        {
            _solver.Layers[layer].Depth[_solver.Cell(x, z)] *= 1f - part;
            _solver.Wake(_solver.TileOf(layer, x, z));
        }
        WaterEdited();
        return there * part;
    }

    /// <summary>
    /// Fills the hollow under <paramref name="position"/> up to world height <paramref name="level"/>: everything the water
    /// can reach from there without rising above that level, so it lies still. Returns the m³ that were added.
    /// </summary>
    public float Fill(Vector3 position, float level) => Fill(position, level, out _);

    /// <summary><paramref name="atEdge"/>: the water reaches a border of the volume.</summary>
    internal float Fill(Vector3 position, float level, out bool atEdge)
    {
        atEdge = false;
        level -= Corner.Y;
        float added = 0f;
        foreach (var (x, z, layer) in Flood(position, (l, cell) => level))
        {
            atEdge |= x == 0 || z == 0 || x == CellsX - 1 || z == CellsZ - 1;
            var l = _solver.Layers[layer];
            float more = level - l.Floor[_solver.Cell(x, z)] - l.Depth[_solver.Cell(x, z)];
            if (more <= 0f) continue;
            AddDepth(x, z, layer, more);
            added += more;
        }
        WaterEdited();
        return added * CellSize * CellSize;
    }

    /// <summary>Takes away all the water that is joined to the water at <paramref name="position"/>. Returns the m³ there were.</summary>
    public float Drain(Vector3 position)
    {
        float taken = 0f;
        foreach (var (x, z, layer) in Flood(position, (l, cell) => l.Depth[cell] > FluidSolver.Film ? l.Floor[cell] + l.Depth[cell] : float.MinValue))
        {
            ref float depth = ref _solver.Layers[layer].Depth[_solver.Cell(x, z)];
            taken += depth;
            depth = 0f;
            _solver.Wake(_solver.TileOf(layer, x, z));
        }
        WaterEdited();
        return taken * CellSize * CellSize;
    }

    /// <summary>Takes all the water away.</summary>
    public void Clear()
    {
        for (int i = 0; i < _solver.Layers.Count; i++)
        {
            var layer = _solver.Layers[i];
            Array.Clear(layer.Depth);
            Array.Clear(layer.FlowX);
            Array.Clear(layer.FlowZ);
            foreach (var tile in _solver.Tiles[i])
            {
                tile.Deepest = 0f;
                _solver.Wake(tile);
            }
        }
        _accumulator = 0f;
        _movers.Clear();
        WaterEdited();
    }

    /// <summary>The spaces joined to the one under a position, where the water of each stands at <paramref name="level"/>.</summary>
    private List<(int x, int z, int layer)> Flood(Vector3 position, Func<FluidLayer, int, float> level)
    {
        var found = new List<(int x, int z, int layer)>();
        int px = (int)MathF.Floor((position.X - Corner.X) / CellSize), pz = (int)MathF.Floor((position.Z - Corner.Z) / CellSize);
        if (!Find(position, out int first, out int start)) return found;
        if (level(_solver.Layers[first], start) <= _solver.Layers[first].Floor[start]) return found;

        var seen = new HashSet<(int x, int z, int layer)> { (px, pz, first) };
        found.Add((px, pz, first));
        for (int i = 0; i < found.Count; i++)
        {
            var (x, z, layer) = found[i];
            var a = _solver.Layers[layer];
            int cellA = _solver.Cell(x, z);
            float levelA = level(a, cellA);
            foreach (var side in Sides(x, z))
            {
                if (!Inside(side.x, side.z)) continue;
                int cellB = _solver.Cell(side.x, side.z);
                for (int j = 0; j < _solver.Layers.Count; j++)
                {
                    var b = _solver.Layers[j];
                    float bottom = MathF.Max(a.Floor[cellA], b.Floor[cellB]);
                    if (bottom >= MathF.Min(a.Ceiling[cellA], b.Ceiling[cellB])) continue;
                    if (bottom >= levelA || level(b, cellB) <= b.Floor[cellB]) continue;
                    if (seen.Add((side.x, side.z, j))) found.Add((side.x, side.z, j));
                }
            }
        }
        return found;
    }

    // ---- saving --------------------------------------------------------------------------------------------

    private const byte SaveVersion = 1;
    private const float SaveUnit = 0.0001f;   // heights are kept to a tenth of a millimetre

    /// <summary>Where the water is, as compact text for <see cref="LoadWater"/>. Its movement is not kept.</summary>
    public string SaveWater() => Convert.ToBase64String(WaterBytes());

    /// <summary>
    /// Puts the water back as <see cref="SaveWater"/> found it, at rest, in place of what is there. The volume must have the
    /// same number of columns.
    /// </summary>
    public void LoadWater(string saved) => LoadWater(Convert.FromBase64String(saved));

    /// <summary>Writes what <see cref="SaveWater"/> gives to a file.</summary>
    public void SaveWaterFile(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllBytes(file, WaterBytes());
    }

    /// <summary>Loads a file written by <see cref="SaveWaterFile"/> (a relative path is relative to the executable).</summary>
    public void LoadWaterFile(string path) => LoadWater(SecureFile.ReadAllBytes(ModelCache.ResolvePath(path)));

    // For every column how many of its spaces have water, then the floor, surface and ceiling of each: as the difference with
    // the one before, which is small or 0 in a lake
    private byte[] WaterBytes()
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(new DeflateStream(bytes, CompressionLevel.Optimal)))
        {
            writer.Write(SaveVersion);
            writer.Write(CellsX);
            writer.Write(CellsZ);
            int lastFloor = 0, lastTop = 0;
            for (int z = 0; z < CellsZ; z++)
            for (int x = 0; x < CellsX; x++)
            {
                int cell = _solver.Cell(x, z);
                byte count = 0;
                foreach (var layer in _solver.Layers) if (layer.Depth[cell] >= SaveUnit) count++;
                writer.Write(count);
                if (count == 0) continue;
                foreach (var layer in _solver.Layers)
                {
                    if (layer.Depth[cell] < SaveUnit) continue;
                    int floor = Units(layer.Floor[cell]), top = Units(layer.Floor[cell] + layer.Depth[cell]);
                    writer.Write7BitEncodedInt(ZigZag(floor - lastFloor));
                    writer.Write7BitEncodedInt(ZigZag(top - lastTop));
                    writer.Write7BitEncodedInt(layer.Ceiling[cell] >= FluidSolver.Solid ? 0 : Math.Max(Units(layer.Ceiling[cell]) - floor, 1));
                    (lastFloor, lastTop) = (floor, top);
                }
            }
        }
        return bytes.ToArray();
    }

    private static int Units(float metres) => (int)MathF.Round(Math.Clamp(metres, -1e5f, 1e5f) / SaveUnit);
    private static int ZigZag(int value) => (value << 1) ^ (value >> 31);
    private static int UnZigZag(int value) => (int)((uint)value >> 1) ^ -(value & 1);

    private void LoadWater(byte[] saved)
    {
        // Read all of it before anything changes
        var columns = new List<(int x, int z, FluidSpan[] spans, float[] depths)>();
        try
        {
            using var reader = new BinaryReader(new DeflateStream(new MemoryStream(saved), CompressionMode.Decompress));
            byte version = reader.ReadByte();
            if (version != SaveVersion) throw new InvalidDataException($"The saved water has version {version}, expected {SaveVersion}.");
            int cellsX = reader.ReadInt32(), cellsZ = reader.ReadInt32();
            if (cellsX != CellsX || cellsZ != CellsZ)
                throw new InvalidDataException($"The saved water is for {cellsX} x {cellsZ} columns, but '{Name}' has {CellsX} x {CellsZ}.");
            int floor = 0, top = 0;
            for (int z = 0; z < CellsZ; z++)
            for (int x = 0; x < CellsX; x++)
            {
                int count = reader.ReadByte();
                if (count == 0) continue;
                if (count > MaxLayers) throw new InvalidDataException("The saved water is damaged.");
                var spans = new FluidSpan[count];
                var depths = new float[count];
                for (int i = 0; i < count; i++)
                {
                    floor += UnZigZag(reader.Read7BitEncodedInt());
                    top += UnZigZag(reader.Read7BitEncodedInt());
                    int space = reader.Read7BitEncodedInt();
                    spans[i] = new FluidSpan(floor * SaveUnit + Corner.Y, space == 0 ? float.PositiveInfinity : (floor + space) * SaveUnit + Corner.Y);
                    depths[i] = MathF.Max((top - floor) * SaveUnit, 0f);
                }
                columns.Add((x, z, spans, depths));
            }
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("The saved water is cut short.", e);
        }

        // The ground under the water comes with it, so it lies right at once. In a scene the rest is read again.
        Clear();
        foreach (var (x, z, spans, depths) in columns)
        {
            ChangeColumn(x, z, spans);
            for (int i = 0; i < depths.Length; i++) AddDepth(x, z, i, depths[i]);
        }
        GroundVersion++;
    }

    /// <summary>The water as it was after it was last edited. The same object for as long as only the simulation moves it.</summary>
    internal sealed class WaterState
    {
        public required (Vector3 position, float width, float depth, float cellSize) Box { get; init; }
        public required string Text { get; init; }
    }

    internal WaterState CaptureWater() => _captured ??= new WaterState { Box = (Position, Width, Depth, CellSize), Text = SaveWater() };

    internal void RestoreWater(WaterState state)
    {
        SetBox(state.Box.position, state.Box.width, state.Box.depth, state.Box.cellSize);   // it may have been resized since
        LoadWater(state.Text);
        _captured = state;
    }

    private void WaterEdited() => _captured = null;

    // ---- stirring ----------------------------------------------------------------------------------------

    /// <summary>
    /// Something falls in at <paramref name="position"/>: the water jumps aside, and rings run out from there. Strength 1 is a
    /// stone thrown in, 3 a boulder.
    /// </summary>
    public void Splash(Vector3 position, float strength = 1f, float radius = 0.5f)
    {
        if (strength > 0f) Stir(position, radius, Vector2.Zero, 0f, MathF.Min(strength, 5f) * 1.2f);
    }

    /// <summary>
    /// Moves the water around <paramref name="position"/> along: it gets closer to <paramref name="velocity"/> (m/s along x and
    /// z) by <paramref name="amount"/> (0 = not at all, 1 = all the way), less so towards the edge of the disc.
    /// </summary>
    public void Push(Vector3 position, Vector2 velocity, float radius = 0.5f, float amount = 1f)
    {
        if (amount > 0f) Stir(position, radius, velocity, MathF.Min(amount, 1f), 0f);
    }

    // Changes only how it flows, never how much there is: the next step keeps the flows out of walls and dry columns
    private void Stir(Vector3 position, float radius, Vector2 velocity, float amount, float outward)
    {
        if (!float.IsFinite(position.X + position.Y + position.Z + velocity.X + velocity.Y)) return;
        radius = MathF.Max(radius, 1.5f * CellSize);
        float cx = position.X - Corner.X, cz = position.Z - Corner.Z;
        int x0 = (int)Math.Clamp(MathF.Floor((cx - radius) / CellSize), 0f, CellsX), x1 = (int)Math.Clamp(MathF.Ceiling((cx + radius) / CellSize), -1f, CellsX - 1);
        int z0 = (int)Math.Clamp(MathF.Floor((cz - radius) / CellSize), 0f, CellsZ), z1 = (int)Math.Clamp(MathF.Ceiling((cz + radius) / CellSize), -1f, CellsZ - 1);
        for (int z = z0; z <= z1; z++)
        for (int x = x0; x <= x1; x++)
        {
            int layer = LayerBelow(x, z, position.Y);
            if (layer < 0) continue;
            var l = _solver.Layers[layer];
            int cell = _solver.Cell(x, z);
            float depth = MathF.Min(l.Depth[cell], l.Ceiling[cell] - l.Floor[cell]);
            if (depth <= FluidSolver.Film) continue;

            // Through the west and the north side
            float dx = x * CellSize - cx, dz = (z + 0.5f) * CellSize - cz;
            bool changed = Change(ref l.FlowX[cell], velocity.X, dx, dx * dx + dz * dz);
            dx = (x + 0.5f) * CellSize - cx;
            dz = z * CellSize - cz;
            changed |= Change(ref l.FlowZ[cell], velocity.Y, dz, dx * dx + dz * dz);
            if (changed) _solver.Wake(_solver.TileOf(layer, x, z));

            bool Change(ref float flow, float speed, float away, float distance2)
            {
                float weight = 1f - distance2 / (radius * radius);
                if (weight <= 0f) return false;
                flow += (speed * depth - flow) * amount * weight + outward * away / radius * weight * MathF.Min(depth, radius);
                return true;
            }
        }
    }

    // Where the things that move through the water were
    private readonly Dictionary<GameObject, (Vector3 position, bool inside)> _movers = new();
    private readonly List<GameObject> _gone = new();

    /// <summary>What falls in splashes, and what moves through the water drags it along. Called by <see cref="Scene.Update"/>.</summary>
    internal void TrackMovers(IEnumerable<GameObject> movers, float deltaTime)
    {
        if (Interaction <= 0f || deltaTime <= 0f) return;
        foreach (var obj in movers)
        {
            var bounds = obj.Bounds;
            var center = bounds.Center;
            bool inside = TryGetSurface(center, out float surface) && bounds.Min.Y < surface;
            bool known = _movers.TryGetValue(obj, out var before);
            _movers[obj] = (center, inside);
            if (!inside || !known) continue;

            var velocity = (center - before.position) / deltaTime;
            if (velocity.LengthSquared > 50f * 50f) continue;   // put somewhere else
            float radius = MathF.Max(bounds.Size.X, bounds.Size.Z) * 0.5f;
            if (!before.inside && velocity.Y < -0.5f)
                Splash(center, MathF.Min(-velocity.Y * 0.35f, 3f) * Interaction, radius * 1.5f);

            // Only what overtakes the water: what drifts with it has nothing to add
            var over = velocity.Xz - GetVelocity(center);
            if (velocity.Xz.LengthSquared < 0.1f || over.LengthSquared < 0.1f) continue;
            float filled = MathF.Min((surface - bounds.Min.Y) / MathF.Max(GetDepth(center), 0.01f), 1f);   // of the depth
            Push(center, velocity.Xz, radius * 1.3f, (1f - MathF.Exp(-6f * deltaTime)) * filled * Interaction);
        }

        foreach (var obj in _movers.Keys) if (obj.IsDestroyed || obj.Scene == null) _gone.Add(obj);
        foreach (var obj in _gone) _movers.Remove(obj);
        _gone.Clear();
    }

    private void AddDepth(int x, int z, int layer, float depth)
    {
        ref float cell = ref _solver.Layers[layer].Depth[_solver.Cell(x, z)];
        cell += depth;
        var tile = _solver.TileOf(layer, x, z);
        tile.Deepest = MathF.Max(tile.Deepest, cell);
        _solver.Wake(tile);
    }

    private void FindDisc(Vector3 position, float radius)
    {
        _disc.Clear();
        radius = MathF.Max(radius, 0f);
        float px = (position.X - Corner.X) / CellSize, pz = (position.Z - Corner.Z) / CellSize, r = radius / CellSize;
        int midX = (int)MathF.Floor(px), midZ = (int)MathF.Floor(pz);
        int x0 = Math.Max((int)MathF.Floor(px - r), 0), x1 = Math.Min((int)MathF.Floor(px + r), CellsX - 1);
        int z0 = Math.Max((int)MathF.Floor(pz - r), 0), z1 = Math.Min((int)MathF.Floor(pz + r), CellsZ - 1);
        for (int z = z0; z <= z1; z++)
        for (int x = x0; x <= x1; x++)
        {
            float dx = x + 0.5f - px, dz = z + 0.5f - pz;
            if (dx * dx + dz * dz > r * r && (x != midX || z != midZ)) continue;   // however small, it covers one column
            int layer = LayerBelow(x, z, position.Y);
            if (layer >= 0) _disc.Add((x, z, layer));
        }
    }

    // ---- questions ---------------------------------------------------------------------------------------

    /// <summary>
    /// The height of the water's surface at <paramref name="position"/>, on the floor closest below it. False if it is dry
    /// there, or outside the volume.
    /// </summary>
    public bool TryGetSurface(Vector3 position, out float height)
    {
        height = 0f;
        if (!Find(position, out int layer, out int cell)) return false;
        var l = _solver.Layers[layer];
        if (l.Depth[cell] <= 0f) return false;
        height = Corner.Y + MathF.Min(l.Floor[cell] + l.Depth[cell], l.Ceiling[cell]);
        return true;
    }

    /// <summary>Metres of water on the floor closest below <paramref name="position"/> (0 = dry, or outside).</summary>
    public float GetDepth(Vector3 position)
    {
        if (!Find(position, out int layer, out int cell)) return 0f;
        var l = _solver.Layers[layer];
        return MathF.Min(l.Depth[cell], l.Ceiling[cell] - l.Floor[cell]);
    }

    /// <summary>How fast the water moves there, in m/s along x and z.</summary>
    public Vector2 GetVelocity(Vector3 position)
    {
        if (!Find(position, out int layer, out int cell)) return Vector2.Zero;
        var l = _solver.Layers[layer];
        float depth = MathF.Min(l.Depth[cell], l.Ceiling[cell] - l.Floor[cell]);
        if (depth <= FluidSolver.Film) return Vector2.Zero;
        return new Vector2(l.FlowX[cell] + l.FlowX[cell + 1], l.FlowZ[cell] + l.FlowZ[cell + _solver.Stride]) * (0.5f / depth);
    }

    /// <summary>Where a ray first meets water at least <paramref name="shallowest"/> deep, as metres along it. False if it does not within <paramref name="reach"/>.</summary>
    internal bool Raycast(Ray ray, float reach, out float distance, float shallowest = 0.02f)
    {
        distance = 0f;
        // The stretch of the ray that is inside the borders
        float from = 0f, to = reach;
        if (!Clip(ray.Origin.X, ray.Direction.X, Corner.X, Corner.X + Width) || !Clip(ray.Origin.Z, ray.Direction.Z, Corner.Z, Corner.Z + Depth)) return false;
        float step = CellSize * 0.5f;
        for (float t = from; t <= to + step; t += step)
        {
            var point = ray.GetPoint(MathF.Min(t, to));
            if (!TryGetSurface(point, out float surface) || point.Y > surface || GetDepth(point) < shallowest) continue;
            // Back up to the surface, or stay at the side of the water
            float above = ray.Direction.Y < -1e-4f ? (surface - point.Y) / -ray.Direction.Y : 0f;
            distance = MathF.Max(MathF.Min(t, to) - MathF.Min(above, step), 0f);
            return true;
        }
        return false;

        bool Clip(float origin, float direction, float low, float high)
        {
            if (MathF.Abs(direction) < 1e-6f) return origin >= low && origin <= high;
            float a = (low - origin) / direction, b = (high - origin) / direction;
            from = MathF.Max(from, MathF.Min(a, b));
            to = MathF.Min(to, MathF.Max(a, b));
            return from <= to;
        }
    }

    private bool Find(Vector3 position, out int layer, out int cell)
    {
        int x = (int)MathF.Floor((position.X - Corner.X) / CellSize), z = (int)MathF.Floor((position.Z - Corner.Z) / CellSize);
        layer = -1;
        cell = 0;
        if (!Inside(x, z)) return false;
        cell = _solver.Cell(x, z);
        layer = LayerBelow(x, z, position.Y);
        return layer >= 0;
    }

    private bool Inside(int x, int z) => x >= 0 && z >= 0 && x < CellsX && z < CellsZ;

    /// <summary>The space with the highest floor below world height <paramref name="y"/> (a cell's width of tolerance), or -1.</summary>
    private int LayerBelow(int x, int z, float y)
    {
        int cell = _solver.Cell(x, z);
        for (int i = _solver.Layers.Count - 1; i >= 0; i--)
        {
            float floor = _solver.Layers[i].Floor[cell];
            if (floor < FluidSolver.Solid && floor <= y - Corner.Y + CellSize) return i;
        }
        return -1;
    }

    /// <summary>The space of a column closest to a height above <see cref="Corner"/>, or -1 if it is solid.</summary>
    private int ClosestLayer(int x, int z, float height)
    {
        int cell = _solver.Cell(x, z), best = -1;
        float closest = float.MaxValue;
        for (int i = 0; i < _solver.Layers.Count; i++)
        {
            var layer = _solver.Layers[i];
            if (layer.Floor[cell] >= FluidSolver.Solid) continue;
            float distance = MathF.Max(MathF.Max(layer.Floor[cell] - height, height - layer.Ceiling[cell]), 0f);
            if (distance >= closest) continue;
            closest = distance;
            best = i;
        }
        return best;
    }
}
