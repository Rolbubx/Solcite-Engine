// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Which parts of SAAIL's global distance field, or of its lighting cache, have to be redone, without the GPU side. Each level is as wide as
/// the grid of probes of the same number (<see cref="SaailGrids"/>) and moves with it: it has one brick of
/// <see cref="Side"/> points a side around every probe, at the same wrapped place.
/// </summary>
internal sealed class FieldBricks
{
    /// <summary>Points along a side of a brick. The same in field.glsl (FIELD_BRICK).</summary>
    public const int Side = 8;

    public readonly record struct Brick(int Level, Vector3i At);

    private struct Slot
    {
        public Vector3i At;    // the probe it is around
        public bool Dirty;     // to be merged again
        public bool Fresh;     // merged since it entered
    }

    private Slot[][] _slots = Array.Empty<Slot[]>();
    private readonly List<(Brick Brick, float Urgency)> _sorted = new();

    public Vector3i Counts { get; private set; }

    /// <summary>Bricks to be merged.</summary>
    public int DirtyCount { get; private set; }

    /// <summary>Those of them that show another place since they entered.</summary>
    public int EnteringCount { get; private set; }

    /// <summary>Marks everything.</summary>
    public void Reset(Vector3i counts)
    {
        Counts = counts;
        int total = counts.X * counts.Y * counts.Z;
        _slots = new Slot[SaailGrids.Levels][];
        for (int level = 0; level < _slots.Length; level++)
        {
            _slots[level] = new Slot[total];
            for (int i = 0; i < total; i++) _slots[level][i] = new Slot { At = new Vector3i(int.MinValue), Dirty = true };
        }
        DirtyCount = EnteringCount = total * SaailGrids.Levels;
    }

    /// <summary>Follows a grid of probes; bricks that enter have to be merged.</summary>
    public void Follow(int level, Vector3i origin)
    {
        for (int z = 0; z < Counts.Z; z++)
            for (int y = 0; y < Counts.Y; y++)
                for (int x = 0; x < Counts.X; x++)
                {
                    var at = origin + new Vector3i(x, y, z);
                    ref var slot = ref _slots[level][IndexOf(at)];
                    if (slot.At == at) continue;
                    if (!slot.Dirty) DirtyCount++;
                    if (!slot.Dirty || slot.Fresh) EnteringCount++;
                    slot = new Slot { At = at, Dirty = true };
                }
    }

    public int Total => Counts.X * Counts.Y * Counts.Z * _slots.Length;

    /// <summary>One of all bricks, by number (0 to <see cref="Total"/>).</summary>
    public Brick BrickAt(int index)
    {
        int perLevel = Counts.X * Counts.Y * Counts.Z;
        return new Brick(index / perLevel, _slots[index / perLevel][index % perLevel].At);
    }

    /// <summary>
    /// The bricks (first and last, both included) a box touches, or comes within <paramref name="reach"/> metres of. Its
    /// distances end a spacing away (the default).
    /// </summary>
    public static (Vector3i First, Vector3i Last) Reached(Aabb box, float spacing, Vector3i origin, Vector3i counts, float? reach = null)
    {
        // A brick covers half a spacing on every side of its probe
        var around = new Vector3(reach ?? spacing);
        var first = Vector3.ComponentMax((box.Min - around) / spacing - new Vector3(0.5f), (Vector3)origin);
        var last = Vector3.ComponentMin((box.Max + around) / spacing + new Vector3(0.5f), (Vector3)(origin + counts - Vector3i.One));
        return (new Vector3i((int)MathF.Ceiling(first.X), (int)MathF.Ceiling(first.Y), (int)MathF.Ceiling(first.Z)),
                new Vector3i((int)MathF.Floor(last.X), (int)MathF.Floor(last.Y), (int)MathF.Floor(last.Z)));
    }

    /// <summary>Something in <paramref name="box"/> (metres) appeared, moved or went away.</summary>
    public void Mark(Aabb box, int level, float spacing, Vector3i origin, float? reach = null)
    {
        var (first, last) = Reached(box, spacing, origin, Counts, reach);
        for (int z = first.Z; z <= last.Z; z++)
            for (int y = first.Y; y <= last.Y; y++)
                for (int x = first.X; x <= last.X; x++)
                {
                    ref var slot = ref _slots[level][IndexOf(new Vector3i(x, y, z))];
                    if (slot.Dirty) continue;
                    slot.Dirty = true;
                    DirtyCount++;
                }
    }

    /// <summary>
    /// Takes the most urgent bricks off the list: first those that show another place's distances since they entered, then
    /// the ones nearest to the camera, in steps of their own level.
    /// </summary>
    public void Take(Vector3 eye, Func<int, float> spacing, int most, List<Brick> into)
    {
        into.Clear();
        if (DirtyCount == 0 || most <= 0) return;
        _sorted.Clear();
        for (int level = 0; level < _slots.Length; level++)
        {
            var middle = eye / spacing(level);
            foreach (ref var slot in _slots[level].AsSpan())
                if (slot.Dirty) _sorted.Add((new Brick(level, slot.At), ((Vector3)slot.At - middle).Length + (slot.Fresh ? 1000f : 0f)));
        }
        if (_sorted.Count > most) _sorted.Sort((a, b) => a.Urgency.CompareTo(b.Urgency));
        for (int i = 0; i < Math.Min(most, _sorted.Count); i++)
        {
            var brick = _sorted[i].Brick;
            ref var slot = ref _slots[brick.Level][IndexOf(brick.At)];
            slot.Dirty = false;
            if (!slot.Fresh) EnteringCount--;
            slot.Fresh = true;
            into.Add(brick);
        }
        DirtyCount -= into.Count;
    }

    /// <summary>A brick's place in the texture, in bricks.</summary>
    public Vector3i Wrapped(Vector3i at)
    {
        return new Vector3i(Mod(at.X, Counts.X), Mod(at.Y, Counts.Y), Mod(at.Z, Counts.Z));
        static int Mod(int a, int n) => (a % n + n) % n;
    }

    private int IndexOf(Vector3i at)
    {
        var place = Wrapped(at);
        return place.X + Counts.X * (place.Y + Counts.Y * place.Z);
    }
}
