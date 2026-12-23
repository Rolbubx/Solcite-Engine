// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The probes of SAAIL, without the GPU side: <see cref="Levels"/> nested grids around the camera, each
/// <see cref="Widening"/> times as wide as the one inside it, and which probe to redo next. The grids move in whole steps,
/// so probes stand still in the world. A probe's place in the texture is its number along each axis modulo the size of the
/// grid ("wrapped"): when a grid moves, the probes it keeps stay where they are, and only the ones entering it take the
/// places of those that left. The scrolling volumes of Majercik et al. (DDGI) and the nested clipmaps of Lumen do the same.
/// </summary>
internal sealed class SaailGrids
{
    /// <summary>Number of nested grids. The same in gi_probes.glsl (GI_LEVELS).</summary>
    public const int Levels = 3;

    /// <summary>How much wider each grid is than the one inside it.</summary>
    public const int Widening = 4;

    /// <summary>Rounds over all probes at full speed after a change: enough for a few bounces and the smoothing.</summary>
    public const int SettleRounds = 4;

    /// <summary>How far the camera may get from the middle of a grid before it moves, in cells. More than half a cell, so
    /// a camera swaying around one spot does not make it jump back and forth.</summary>
    private const float Slack = 0.75f;

    /// <summary>A grid hands over to the next one across its outer cells: this many, or this share of its half width if that is less.</summary>
    private const float FadeCells = 1.5f, MostFade = 0.6f;

    /// <summary>Seconds a new probe takes to come in, so that it does not pop.</summary>
    private const float FadeInTime = 0.4f;

    // What the shaders read per probe in the w of its shift: 0..1 how far it has come in, or one of these
    private const float ShutIn = 0f, Pending = -1f;

    private struct Slot
    {
        public Vector3i Probe;    // its number in the world: it stands at Probe * spacing
        public int? Around;       // hash of what stood around it when it was placed (null = not placed yet)
        public Vector3? Shift;    // from its point of the grid; null = shut in
        public bool Done;
        public long DoneAt;       // the update it was last redone in
        public int Turns;         // how often it was redone
    }

    private Slot[] _slots = Array.Empty<Slot>();
    private readonly Vector3i[] _origins = new Vector3i[Levels];
    private readonly List<int> _comingIn = new();
    private readonly PriorityQueue<int, float> _best = new();
    private float _spacing;
    private long _update;
    private int _settle;

    /// <summary>Probes along each axis, the same for every grid.</summary>
    public Vector3i Counts { get; private set; }

    public int PerLevel => Counts.X * Counts.Y * Counts.Z;
    public int Total => _slots.Length;

    /// <summary>Probes that have not been done since they entered their grid.</summary>
    public int PendingCount { get; private set; }

    /// <summary>True after a change, until every probe has had its rounds.</summary>
    public bool Settling => _settle > 0;

    /// <summary>Per probe, its shift (xyz) and state (w), in the order of the texture's layer (<see cref="IrradianceMaps.ShiftLayer"/>).</summary>
    public Vector4[] Shifts { get; private set; } = Array.Empty<Vector4>();

    /// <summary>True when <see cref="Shifts"/> changed since it was last sent to the GPU.</summary>
    public bool ShiftsChanged { get; set; }

    /// <summary>The probes whose <see cref="Shifts"/> changed since the list was last emptied, some perhaps twice.</summary>
    public List<int> ChangedStates { get; } = new();

    public static Vector3i CountsFor(SaailQuality quality) => quality switch
    {
        SaailQuality.Low => new(10, 8, 10),
        SaailQuality.High => new(16, 12, 16),
        _ => new(12, 10, 12),
    };

    /// <summary>GPU and CPU time spent on probes per frame, in milliseconds.</summary>
    public static float BudgetFor(SaailQuality quality) => quality switch
    {
        SaailQuality.Low => 1f,
        SaailQuality.High => 4f,
        _ => 2f,
    };

    /// <summary>Metres between the probes of a grid.</summary>
    public float Spacing(int level) => _spacing * Pow(level);

    /// <summary>The number of a grid's first probe.</summary>
    public Vector3i Origin(int level) => _origins[level];

    /// <summary>Where a grid's first probe is in the texture.</summary>
    public Vector3i Wrap(int level) => Wrapped(_origins[level]);

    /// <summary>
    /// The box around the camera a grid serves: full within <paramref name="half"/>, gone <paramref name="fade"/> further.
    /// It never reaches past the grid, wherever in its <see cref="Slack"/> the camera is.
    /// </summary>
    public void Reach(int level, out Vector3 half, out Vector3 fade)
    {
        var cells = UsableCells(Counts);
        var fading = Vector3.ComponentMin(new Vector3(FadeCells), cells * MostFade);
        half = (cells - fading) * Spacing(level);
        fade = fading * Spacing(level);
    }

    /// <summary>Sets the size of the grids. Returns true if they start again from nothing.</summary>
    public bool Configure(SaailQuality quality, float distance)
    {
        var counts = CountsFor(quality);
        distance = float.IsFinite(distance) ? Math.Clamp(distance, SaailSettings.MinDistance, SaailSettings.MaxDistance) : 100f;
        float spacing = distance / (UsableCells(counts).X * Pow(Levels - 1));
        if (counts == Counts && spacing == _spacing) return false;
        Counts = counts;
        _spacing = spacing;
        Reset();
        return true;
    }

    /// <summary>Forgets every probe.</summary>
    public void Reset()
    {
        _slots = new Slot[PerLevel * Levels];
        Shifts = new Vector4[_slots.Length];
        Array.Fill(Shifts, new Vector4(0f, 0f, 0f, Pending));
        ShiftsChanged = true;
        ChangedStates.Clear();
        ChangedStates.AddRange(Enumerable.Range(0, _slots.Length));
        PendingCount = _slots.Length;
        _comingIn.Clear();
        for (int level = 0; level < Levels; level++)
        {
            _origins[level] = default;
            Enter(level, everything: true);
        }
        Settle();
    }

    /// <summary>Moves the grids along with the camera.</summary>
    public void Follow(Vector3 eye)
    {
        var middle = new Vector3(Counts.X - 1, Counts.Y - 1, Counts.Z - 1) * 0.5f;
        for (int level = 0; level < Levels; level++)
        {
            var wanted = eye / Spacing(level) - middle;
            var origin = _origins[level];
            var moved = new Vector3i(Step(wanted.X, origin.X), Step(wanted.Y, origin.Y), Step(wanted.Z, origin.Z));
            if (moved == origin) continue;
            _origins[level] = moved;
            Enter(level, everything: false);
        }

        static int Step(float wanted, int now) => MathF.Abs(wanted - now) > Slack ? (int)MathF.Round(wanted) : now;
    }

    /// <summary>Gives every place of a grid the probe that belongs there now; those that are new to it have to be done.</summary>
    private void Enter(int level, bool everything)
    {
        var origin = _origins[level];
        for (int z = 0; z < Counts.Z; z++)
            for (int y = 0; y < Counts.Y; y++)
                for (int x = 0; x < Counts.X; x++)
                {
                    var probe = origin + new Vector3i(x, y, z);
                    int index = IndexOf(level, probe);
                    ref var slot = ref _slots[index];
                    if (!everything && slot.Probe == probe) continue;
                    if (slot.Done) PendingCount++;
                    slot = new Slot { Probe = probe };
                    SetShift(index, new Vector4(0f, 0f, 0f, Pending));
                }
    }

    /// <summary>The lights or objects changed: redo everything a few times.</summary>
    public void Settle() => _settle = Total * SettleRounds;

    /// <summary>
    /// The next probes to redo, the most urgent first: the new ones, nearest first, then those that have waited longest for
    /// how near they are. Distances count in cells, so that every grid fills up from the camera outwards at the same pace.
    /// </summary>
    public void Next(Vector3 eye, int count, bool newOnly, List<int> into)
    {
        into.Clear();
        _best.Clear();
        if (count <= 0 || (newOnly && PendingCount == 0)) return;
        _update++;
        for (int i = 0; i < _slots.Length; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Done && newOnly) continue;
            float cells = ((Vector3)slot.Probe - eye / Spacing(i % (Counts.X * Levels) / Counts.X)).Length;
            float urgency = slot.Done ? (_update - slot.DoneAt) / (cells + 2f) : 1e12f / (cells + 1f);
            if (_best.Count < count) _best.Enqueue(i, urgency);
            else _best.EnqueueDequeue(i, urgency);   // drops the least urgent
        }
        while (_best.TryDequeue(out int index, out _)) into.Add(index);
        into.Reverse();
    }

    /// <summary>Where a probe is in the texture, all grids side by side.</summary>
    public Vector3i Texel(int index)
    {
        int width = Counts.X * Levels;
        return new Vector3i(index % width, index / width % Counts.Y, index / (width * Counts.Y));
    }

    public int LevelOf(int index) => Texel(index).X / Counts.X;

    /// <summary>The probe's point of the grid.</summary>
    public Vector3 PointOf(int index) => (Vector3)_slots[index].Probe * Spacing(LevelOf(index));

    public (int? Around, Vector3? Shift, bool Done) StateOf(int index)
    {
        ref var slot = ref _slots[index];
        return (slot.Around, slot.Shift, slot.Done);
    }

    /// <summary>How often a probe has been redone since it entered its grid.</summary>
    public int TurnOf(int index) => _slots[index].Turns;

    /// <summary>A probe has been redone (or found to be shut in, with no <paramref name="shift"/>).</summary>
    public void Finish(int index, int around, Vector3? shift, bool atOnce)
    {
        ref var slot = ref _slots[index];
        bool isNew = !slot.Done || (slot.Shift == null && shift != null);
        if (!slot.Done) PendingCount--;
        slot.Around = around;
        slot.Shift = shift;
        slot.Done = true;
        slot.DoneAt = _update;
        slot.Turns++;
        if (_settle > 0) _settle--;

        float state = shift == null ? ShutIn : !isNew ? Shifts[index].W : atOnce ? 1f : 0.01f;
        if (shift != null && isNew && !atOnce) _comingIn.Add(index);
        SetShift(index, new Vector4(shift ?? Vector3.Zero, state));
    }

    /// <summary>Lets new probes come in a little further.</summary>
    public void FadeIn(float seconds)
    {
        for (int i = _comingIn.Count - 1; i >= 0; i--)
        {
            int index = _comingIn[i];
            var shift = Shifts[index];
            if (shift.W > 0f)   // else it left its grid, or was shut in, meanwhile
            {
                shift.W = MathF.Min(shift.W + seconds / FadeInTime, 1f);
                SetShift(index, shift);
                if (shift.W < 1f) continue;
            }
            _comingIn[i] = _comingIn[^1];
            _comingIn.RemoveAt(_comingIn.Count - 1);
        }
    }

    /// <summary>The place of a probe in the arrays and the texture.</summary>
    internal int IndexOf(int level, Vector3i probe)
    {
        var at = Wrapped(probe);
        return level * Counts.X + at.X + Counts.X * Levels * (at.Y + Counts.Y * at.Z);
    }

    private void SetShift(int index, Vector4 value)
    {
        if (Shifts[index] == value) return;
        Shifts[index] = value;
        ShiftsChanged = true;
        ChangedStates.Add(index);
    }

    private Vector3i Wrapped(Vector3i probe)
    {
        return new Vector3i(Mod(probe.X, Counts.X), Mod(probe.Y, Counts.Y), Mod(probe.Z, Counts.Z));
        static int Mod(int a, int n) => (a % n + n) % n;
    }

    /// <summary>Cells between the camera and the closest face of a grid, at worst.</summary>
    private static Vector3 UsableCells(Vector3i counts) => new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1) * 0.5f - new Vector3(Slack);

    private static float Pow(int level) => level == 0 ? 1f : Widening * Pow(level - 1);
}
