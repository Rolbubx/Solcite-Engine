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

    private readonly FluidSolver _solver;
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
        CellSize = cellSize;
        CellsX = Math.Max(1, (int)MathF.Ceiling(width / cellSize - 1e-3f));
        CellsZ = Math.Max(1, (int)MathF.Ceiling(depth / cellSize - 1e-3f));
        Corner = new Vector3(x - CellsX * cellSize * 0.5f, ground, z - CellsZ * cellSize * 0.5f);
        _solver = new FluidSolver(Tiles(CellsX), Tiles(CellsZ), cellSize);

        var layer = _solver.Layers[0];
        for (int cz = 0; cz < CellsZ; cz++) Array.Clear(layer.Floor, _solver.Cell(0, cz), CellsX);
    }

    private static int Tiles(int cells) => (cells + FluidTile.Size - 1) / FluidTile.Size;

    // ---- settings ------------------------------------------------------------------------------------

    /// <summary>Width of a column in metres.</summary>
    public float CellSize { get; }

    public int CellsX { get; }
    public int CellsZ { get; }

    /// <summary>The corner with the smallest x and z, at the height of the ground given at the start.</summary>
    public Vector3 Corner { get; }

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

    /// <summary>Amount of foam where the water runs fast, tumbles or falls (0 = none).</summary>
    public float FoamAmount { get; set; } = 1f;

    // ---- time ----------------------------------------------------------------------------------------

    /// <summary>Moves the water on by <paramref name="deltaTime"/> seconds, in fixed steps.</summary>
    public void Update(float deltaTime)
    {
        _accumulator = MathF.Min(_accumulator + MathF.Max(deltaTime, 0f), MaxStepsPerUpdate * FixedDelta);
        while (_accumulator >= FixedDelta)
        {
            _accumulator -= FixedDelta;
            Step();
        }
    }

    /// <summary>One fixed step of <see cref="FixedDelta"/> seconds.</summary>
    public void Step()
    {
        foreach (var source in Sources)
        {
            if (!source.Enabled || source.Rate == 0f) continue;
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
        return there * part;
    }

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
