// Proprietary (SMLS). Copyright (c) 2026 Jibril El Kholti. Not open source: see LICENSE, part 2.
using System.Runtime.CompilerServices;
using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Which lights have shadow maps, where each one is in the atlas, and what was drawn into it. A map is drawn again only when
/// what it would contain changes: the light itself, its tile, or one of the objects it sees. Nothing here needs the GPU.
/// </summary>
internal sealed class SmlsCache
{
    /// <summary>The shadow maps of one light: one tile for a spot, six for a point light.</summary>
    internal sealed class Entry
    {
        public Light Light = null!;
        public SmlsTile[] Tiles = Array.Empty<SmlsTile>();
        public ulong[] Drawn = Array.Empty<ulong>();   // the signature of what each tile holds; 0 = nothing
        public int Size => Tiles.Length > 0 ? Tiles[0].Size : 0;
        internal int Wanted;       // the size its place on screen asks for, before the atlas is shared out
        internal float Priority;
        internal long Frame;
    }

    /// <summary>An object that can cast a shadow this frame, and a hash of everything that shapes its shadow.</summary>
    internal readonly record struct Caster(GameObject Object, Aabb Bounds, ulong Hash);

    private readonly Dictionary<Light, Entry> _entries = new();
    private readonly List<Entry> _order = new();
    private readonly List<Light> _gone = new();
    private long _frame;

    private SmlsAllocator _allocator = new(SmlsAtlas.SmallSize);

    /// <summary>Side of the atlas. When it changes, everything in it is lost.</summary>
    public int AtlasSize => _allocator.Size;

    /// <summary>The lights that have shadow maps this frame, the most important first.</summary>
    public IReadOnlyList<Entry> Entries => _order;

    /// <summary>
    /// Gives every light that casts shadows a tile (six for a point light) sized by how large its reach is on screen.
    /// </summary>
    /// <param name="pixelsPerUnit">How many pixels a metre spans, one metre from the camera.</param>
    public void Plan(Scene scene, Vector3 viewer, float pixelsPerUnit)
    {
        _frame++;
        _order.Clear();
        foreach (var spot in scene.SpotLights)
            if (spot is { Enabled: true, CastShadow: true }) Want(spot, spot.Position, spot.Range, SmlsAtlas.MaxSpotTile, 1);
        foreach (var point in scene.PointLights)
            if (point is { Enabled: true, CastShadow: true }) Want(point, point.Position, point.Range, SmlsAtlas.MaxPointTile, 6);
        _order.Sort((a, b) => b.Priority.CompareTo(a.Priority));

        var sizes = new int[_order.Count];
        var faces = new int[_order.Count];
        long asked = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            sizes[i] = _order[i].Wanted;
            faces[i] = _order[i].Light is PointLight ? 6 : 1;
            asked += (long)faces[i] * sizes[i] * sizes[i];
        }
        if (AtlasSize < SmlsAtlas.FullSize && asked > (long)AtlasSize * AtlasSize)
        {
            _allocator = new SmlsAllocator(SmlsAtlas.FullSize);
            foreach (var entry in _entries.Values) Forget(entry);
        }
        SmlsAtlas.Fit(sizes, faces, (long)AtlasSize * AtlasSize);

        // First give back the tiles of lights that are gone or change size, then hand out the new ones
        _gone.Clear();
        foreach (var (light, entry) in _entries)
            if (entry.Frame != _frame) _gone.Add(light);
        foreach (var light in _gone)
        {
            Release(_entries[light]);
            _entries.Remove(light);
        }
        for (int i = 0; i < sizes.Length; i++)
            if (_order[i].Size != sizes[i]) Release(_order[i]);

        bool fits = true;
        for (int side = SmlsAtlas.MaxSpotTile; side >= SmlsAllocator.MinTile && fits; side /= 2)
            for (int i = 0; i < sizes.Length && fits; i++)
                if (sizes[i] == side && _order[i].Size == 0) fits = Allocate(_order[i], side, faces[i]);
        if (!fits)
        {
            // Too cut up: start over. Placed from the largest to the smallest, tiles that fit by area always fit.
            _allocator = new SmlsAllocator(AtlasSize);
            foreach (var entry in _order) Forget(entry);
            for (int side = SmlsAtlas.MaxSpotTile; side >= SmlsAllocator.MinTile; side /= 2)
                for (int i = 0; i < sizes.Length; i++)
                    if (sizes[i] == side) Allocate(_order[i], side, faces[i]);
        }
        _order.RemoveAll(e => e.Size == 0);

        void Want(Light light, Vector3 position, float range, int most, int count)
        {
            if (!(range > 0f) || !float.IsFinite(position.X + position.Y + position.Z + range)) return;
            if (!_entries.TryGetValue(light, out var entry)) _entries[light] = entry = new Entry { Light = light };
            float pixels = pixelsPerUnit * range / MathF.Max((position - viewer).Length, range * 0.5f);
            entry.Wanted = SmlsAtlas.TileSize(pixels, entry.Wanted, most);
            entry.Priority = entry.Size > 0 ? pixels * 1.2f : pixels;   // lights keep their place unless clearly outdone
            entry.Frame = _frame;
            _order.Add(entry);
        }
    }

    private bool Allocate(Entry entry, int size, int count)
    {
        var tiles = new SmlsTile[count];
        for (int i = 0; i < count; i++)
        {
            if (_allocator.TryAllocate(size, out tiles[i])) continue;
            while (--i >= 0) _allocator.Free(tiles[i]);
            return false;
        }
        entry.Tiles = tiles;
        entry.Drawn = new ulong[count];
        return true;
    }

    private void Release(Entry entry)
    {
        foreach (var tile in entry.Tiles) _allocator.Free(tile);
        Forget(entry);
    }

    private static void Forget(Entry entry)
    {
        entry.Tiles = Array.Empty<SmlsTile>();
        entry.Drawn = Array.Empty<ulong>();
    }

    /// <summary>The objects that can cast a shadow, each with its hash.</summary>
    /// <param name="shelter">For the rain's map: every solid object, shadow or not, and its level of detail and pose do not count.</param>
    public static void Collect(IReadOnlyList<GameObject> objects, List<Caster> casters, bool shelter = false)
    {
        casters.Clear();
        foreach (var obj in objects)
        {
            // What GameObject.DrawShadow draws
            if ((!obj.CastShadow && !shelter) || !obj.Visible || !obj.Enabled || obj.IsDestroyed || obj.IsPuddle || obj.HiddenShape) continue;
            casters.Add(new Caster(obj, obj.Bounds, Hash(obj, shelter)));
        }
    }

    private static ulong Hash(GameObject obj, bool shelter)
    {
        ulong hash = Mix(0, RuntimeHelpers.GetHashCode(obj));
        Add(ref hash, obj.Transform.WorldMatrix);
        foreach (var part in obj.Model.Parts)
        {
            var mesh = part.Mesh;
            hash = Mix(hash, RuntimeHelpers.GetHashCode(mesh));
            hash = Mix(hash, mesh.Revision);
            if (!shelter) hash = Mix(hash, mesh.LodFor(obj.LodError) * 2 + (obj.UsesGpuClusters(mesh) ? 1 : 0));
            var surface = obj.Surface(part.Material);
            if (surface.IsSolid) continue;
            hash = Mix(hash, RuntimeHelpers.GetHashCode(surface.Diffuse!));
            Add(ref hash, surface.AlphaCutoff);
            Add(ref hash, surface.UvScale.X);
            Add(ref hash, surface.UvScale.Y);
        }
        return !shelter && obj.Pose is { } pose ? Mix(hash, pose.Revision) : hash;
    }

    /// <summary>
    /// What a map drawn now would hold: the view it is drawn from, its tile and every caster in that view, in any order.
    /// The casters in view go to <paramref name="inside"/>. Never 0.
    /// </summary>
    public static ulong Signature(in Matrix4 matrix, SmlsTile tile, List<Caster> casters, List<GameObject> inside)
    {
        inside.Clear();
        ulong hash = Mix(Mix(Mix(0, tile.X), tile.Y), tile.Size);
        Add(ref hash, matrix);
        var frustum = new Frustum(matrix);
        ulong seen = 0;
        foreach (var caster in casters)
        {
            if (!frustum.Intersects(caster.Bounds)) continue;
            inside.Add(caster.Object);
            seen += caster.Hash;
        }
        hash = Mix(Mix(hash, (long)seen), inside.Count);
        return hash == 0 ? 1 : hash;
    }

    private static void Add(ref ulong hash, float value) => hash = Mix(hash, BitConverter.SingleToInt32Bits(value));

    private static void Add(ref ulong hash, in Matrix4 m)
    {
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++) Add(ref hash, m[row, column]);
    }

    // SplitMix64
    private static ulong Mix(ulong hash, long value)
    {
        ulong z = hash + (ulong)value + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
