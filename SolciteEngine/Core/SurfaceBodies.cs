// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The objects whose surfaces stand in SAAIL's lighting cache, and where what they look like changed since the last look:
/// moved, reshaped, painted, another colour or glow. The same objects as in the distance field (<see cref="FieldBodies"/>).
/// </summary>
internal sealed class SurfaceBodies
{
    private sealed class Tracked
    {
        public Matrix4 World;
        public UInt128[] Keys = Array.Empty<UInt128>();
        public SurfaceState[] Looks = Array.Empty<SurfaceState>();
        public (float Height, Vector4 Color)[] Ground = Array.Empty<(float, Vector4)>();   // a terrain's vertices
        public Aabb Bounds = Aabb.Empty;
        public int Seen;
    }

    private readonly Dictionary<GameObject, Tracked> _tracked = new();
    private readonly List<GameObject> _gone = new();
    private int _look;

    public List<(GameObject Object, Aabb Bounds)> Bodies { get; } = new();

    /// <summary>Where something changed at the last look.</summary>
    public List<Aabb> Changes { get; } = new();

    public void Clear()
    {
        _tracked.Clear();
        Bodies.Clear();
        Changes.Clear();
    }

    /// <summary>Compares the scene with what it was the last time.</summary>
    public void Look(IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains)
    {
        Changes.Clear();
        Bodies.Clear();
        _look++;
        foreach (var obj in objects)
        {
            if (!FieldBodies.Belongs(obj)) continue;
            bool isNew = !_tracked.TryGetValue(obj, out var known);
            if (known == null) _tracked[obj] = known = new Tracked();
            known.Seen = _look;

            var terrain = FieldBodies.TerrainOf(obj, terrains);
            var before = known.Bounds;
            bool changed = Refresh(obj, known, out bool reshaped);
            if (changed || reshaped) known.Bounds = obj.Bounds;
            Bodies.Add((obj, known.Bounds));

            if (terrain != null && (isNew || reshaped))
            {
                var edited = LookAtGround(terrain, known);
                if (!changed && edited.IsValid) Changes.Add(edited.Transformed(known.World));
                if (!changed) continue;
            }
            if (!changed && !reshaped) continue;
            if (before.IsValid) Changes.Add(before);
            if (known.Bounds.IsValid && (known.Bounds.Min != before.Min || known.Bounds.Max != before.Max)) Changes.Add(known.Bounds);
        }

        _gone.Clear();
        foreach (var (obj, known) in _tracked)
        {
            if (known.Seen == _look) continue;
            _gone.Add(obj);
            if (known.Bounds.IsValid) Changes.Add(known.Bounds);
        }
        foreach (var obj in _gone) _tracked.Remove(obj);
    }

    private static bool Refresh(GameObject obj, Tracked known, out bool reshaped)
    {
        var parts = obj.Model.Parts;
        bool changed = known.Keys.Length != parts.Count || !known.Bounds.IsValid;
        reshaped = false;
        if (known.Keys.Length != parts.Count)
        {
            known.Keys = new UInt128[parts.Count];
            known.Looks = new SurfaceState[parts.Count];
        }
        var world = obj.Transform.WorldMatrix;
        changed |= world != known.World;
        known.World = world;
        for (int i = 0; i < parts.Count; i++)
        {
            var look = obj.Surface(parts[i].Material);
            changed |= look != known.Looks[i];
            known.Looks[i] = look;
            var key = parts[i].Mesh.GeometryKey;
            reshaped |= key != known.Keys[i];
            known.Keys[i] = key;
        }
        return changed;
    }

    /// <summary>The part of a terrain that was sculpted or painted, in its own coordinates.</summary>
    private static Aabb LookAtGround(Terrain terrain, Tracked known)
    {
        var vertices = terrain.Object.Model.Parts[0].Mesh.Vertices;
        var edited = Aabb.Empty;
        bool all = known.Ground.Length != vertices.Length;
        if (all) known.Ground = new (float, Vector4)[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            var p = vertices[i].Position;
            var now = (p.Y, vertices[i].Color);
            ref var before = ref known.Ground[i];
            if (!all && now == before) continue;
            // The four cells around the vertex change with it
            var cell = new Vector3(terrain.CellWidth, 0f, terrain.CellDepth);
            float low = all ? p.Y : MathF.Min(p.Y, before.Height), high = all ? p.Y : MathF.Max(p.Y, before.Height);
            edited = edited.Encapsulate(new Aabb(new Vector3(p.X, low, p.Z) - cell, new Vector3(p.X, high, p.Z) + cell));
            before = now;
        }
        return edited;
    }
}
