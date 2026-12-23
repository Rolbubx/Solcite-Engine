// Proprietary (SAAIL). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// What stands in SAAIL's global distance field: the meshes of the scene's objects where they are now, and what changed
/// since the last look. Left out are skinned models (for now), transparent objects, and what only the editor shows.
/// </summary>
internal sealed class FieldBodies
{
    public readonly record struct Body(UInt128 Key, MeshDistanceField Field, Matrix4 World, Aabb Bounds);

    private sealed class Tracked
    {
        public Matrix4 World;
        public UInt128[] Keys = Array.Empty<UInt128>();
        public UInt128[] Edits = Array.Empty<UInt128>();   // what an edited mesh was at the last look
        public MeshDistanceField?[] Fields = Array.Empty<MeshDistanceField?>();
        public bool[] Ready = Array.Empty<bool>();
        public Aabb Bounds = Aabb.Empty;
        public int Seen;
    }

    private readonly Dictionary<GameObject, Tracked> _tracked = new();
    private readonly List<GameObject> _gone = new();
    private int _look;

    public List<Body> Bodies { get; } = new();

    /// <summary>Where something appeared, moved, changed shape or went away at the last look.</summary>
    public List<Aabb> Changes { get; } = new();

    public void Clear()
    {
        _tracked.Clear();
        Bodies.Clear();
        Changes.Clear();
    }

    /// <summary>True for the objects the field is made of.</summary>
    public static bool Belongs(GameObject obj) =>
        obj.Visible && !obj.Overlay && !obj.EditorOnly && !obj.IsTransparent && obj.Model.Skeleton == null &&
        !obj.HiddenShape && !obj.IsPuddle;

    /// <summary>Compares the scene with what it was the last time. True if anything is different.</summary>
    public bool Look(IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains, MeshFieldStore store)
    {
        Changes.Clear();
        _look++;
        foreach (var obj in objects)
        {
            if (!Belongs(obj) || IsTerrain(obj, terrains)) continue;
            if (!_tracked.TryGetValue(obj, out var known)) _tracked[obj] = known = new Tracked();
            known.Seen = _look;
            if (!Refresh(obj, known, store)) continue;

            if (known.Bounds.IsValid) Changes.Add(known.Bounds);
            known.Bounds = Aabb.Empty;
            for (int i = 0; i < known.Fields.Length; i++)
                if (known.Fields[i] != null) known.Bounds = known.Bounds.Encapsulate(obj.Model.Parts[i].Mesh.Bounds.Transformed(known.World));
            if (known.Bounds.IsValid) Changes.Add(known.Bounds);
        }

        _gone.Clear();
        foreach (var (obj, known) in _tracked)
        {
            if (known.Seen == _look) continue;
            _gone.Add(obj);
            if (known.Bounds.IsValid) Changes.Add(known.Bounds);
        }
        foreach (var obj in _gone) _tracked.Remove(obj);

        if (Changes.Count == 0) return false;
        Bodies.Clear();
        foreach (var (obj, known) in _tracked)
            for (int i = 0; i < known.Fields.Length; i++)
                if (known.Fields[i] is { } field && MathF.Abs(known.World.Determinant) > 1e-12f)
                    Bodies.Add(new Body(known.Keys[i], field, known.World, obj.Model.Parts[i].Mesh.Bounds.Transformed(known.World)));
        return true;
    }

    /// <summary>Takes in where an object is and the fields of its meshes. True if any of it is new.</summary>
    private static bool Refresh(GameObject obj, Tracked known, MeshFieldStore store)
    {
        var parts = obj.Model.Parts;
        bool changed = false;
        if (known.Keys.Length != parts.Count)
        {
            changed = known.Bounds.IsValid;
            known.Keys = new UInt128[parts.Count];
            known.Edits = new UInt128[parts.Count];
            known.Fields = new MeshDistanceField?[parts.Count];
            known.Ready = new bool[parts.Count];
        }
        var world = obj.Transform.WorldMatrix;
        if (world != known.World)
        {
            changed |= known.Bounds.IsValid;
            known.World = world;
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var key = parts[i].Mesh.GeometryKey;
            if (key == known.Keys[i] && known.Ready[i]) continue;
            // One a script reshapes every frame would be out of date before it is measured: once it rests, it is
            if (parts[i].Mesh.Edited && known.Edits[i] != key)
            {
                known.Edits[i] = key;
                continue;
            }
            // The old shape stays until the new one is measured
            if (!store.Get(parts[i].Mesh, out var field)) continue;
            known.Keys[i] = key;
            known.Ready[i] = true;
            changed |= field != known.Fields[i];
            known.Fields[i] = field;
        }
        return changed;
    }

    /// <summary>Terrains go in by their heights, not as a mesh.</summary>
    public static bool IsTerrain(GameObject obj, IReadOnlyList<Terrain> terrains)
    {
        return TerrainOf(obj, terrains) != null;
    }

    public static Terrain? TerrainOf(GameObject obj, IReadOnlyList<Terrain> terrains)
    {
        foreach (var terrain in terrains) if (terrain.Object == obj) return terrain;
        return null;
    }
}
