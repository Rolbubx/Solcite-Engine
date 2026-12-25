using OpenTK.Mathematics;
using SolciteEngine.Scripting;

namespace SolciteEngine.Core.Fluid;

/// <summary>
/// Shapes the <see cref="FluidVolume"/>s of a scene after its terrains and solid objects. <see cref="Sync"/> looks for what
/// appeared, moved, changed or went away since the last time, and works out again only the tiles of columns around it.
/// <para>A column is what a vertical line through its middle meets: in and out of each solid, the rest is open. A wall
/// thinner than a column can stand between two of those lines, so the way from each column to the next is checked as well:
/// where a surface crosses it and neither column is solid, the first one is closed at that height.</para>
/// </summary>
internal sealed class FluidWorld
{
    private const int Size = FluidTile.Size;
    private const int Side = Size + 1;            // the columns of a tile, and the first ones of the next tiles
    private const float SheetThickness = 0.02f;   // of a surface without a back, like a plane
    private const float SmallestGap = 0.03f;      // lower spaces are filled up (m)

    // Not exactly the middle of the column: the edges of boxes and grids like to be there, and would count twice
    private const float MiddleX = 0.5013f, MiddleZ = 0.4991f;

    // Scripts of the project, so not known here as types: what they move swims or wades, and is no wall
    private static readonly HashSet<string> Waders = new() { "Buoyancy", "PlayerController" };

    private sealed class Tracked
    {
        public required GameObject Object;
        public Terrain? Terrain;
        public float[]? Heights;     // of the terrain, as last seen
        public Matrix4 World;
        public CollisionMode Mode;
        public Model? Model;
        public int Version;
        public Aabb Box;             // in the world
        public TriangleBvh? Triangles;
        public Matrix4 Inverse;
        public bool Mirrored;
        public int Seen;
    }

    private sealed class Shaped
    {
        public required bool[] Dirty;   // per tile
        public int TilesX, TilesZ;
        public int Version;             // of the volume's ground
        public bool Any;
    }

    private readonly Scene _scene;
    private readonly Dictionary<GameObject, Tracked> _tracked = new();
    private readonly Dictionary<FluidVolume, Shaped> _volumes = new();
    private readonly List<GameObject> _objects = new();
    private readonly List<GameObject> _gone = new();
    private int _sync;

    public FluidWorld(Scene scene) => _scene = scene;

    /// <summary>How many tiles the last <see cref="Sync"/> worked out.</summary>
    internal int TilesShaped { get; private set; }

    // ---- what changed ----------------------------------------------------------------------------------

    public void Sync()
    {
        _sync++;
        TilesShaped = 0;
        foreach (var volume in _volumes.Where(p => !p.Key.CollideWithScene || !p.Key.Enabled || p.Value.Version != p.Key.GroundVersion ||
                     !_scene.Fluids.Contains(p.Key)).Select(p => p.Key).ToArray())
            _volumes.Remove(volume);
        foreach (var volume in _scene.Fluids)
        {
            if (!volume.CollideWithScene || !volume.Enabled || _volumes.ContainsKey(volume)) continue;
            int tilesX = (volume.CellsX + Size - 1) / Size, tilesZ = (volume.CellsZ + Size - 1) / Size;
            var dirty = new bool[tilesX * tilesZ];
            Array.Fill(dirty, true);
            _volumes[volume] = new Shaped { Version = volume.GroundVersion, Dirty = dirty, TilesX = tilesX, TilesZ = tilesZ, Any = true };
        }
        if (_volumes.Count == 0) return;

        _scene.CollectEnabled(_objects);
        foreach (var obj in _objects)
            if (HoldsWater(obj)) Follow(obj);
        _gone.Clear();
        foreach (var (obj, tracked) in _tracked)
        {
            if (tracked.Seen == _sync) continue;
            MarkDirty(tracked.Box);
            _gone.Add(obj);
        }
        foreach (var obj in _gone) _tracked.Remove(obj);

        foreach (var (volume, shaped) in _volumes)
            if (shaped.Any) Shape(volume, shaped);
    }

    private static bool HoldsWater(GameObject obj)
    {
        if (obj.EditorOnly || obj.Overlay || obj.Collision == CollisionMode.None || obj.Model.Parts.Count == 0) return false;
        for (var o = obj; o != null; o = o.Parent)
            foreach (var script in o.Scripts)
            {
                if (script is Rigidbody { IsKinematic: false } or Rigidbody { IsTrigger: true } or NavMeshAgent or Puddle or ParticleSystem) return false;
                if (Waders.Contains(script.GetType().Name)) return false;
            }
        return true;
    }

    private void Follow(GameObject obj)
    {
        var world = obj.Transform.WorldMatrix;
        var mode = obj.Collision;
        if (!_tracked.TryGetValue(obj, out var tracked))
        {
            tracked = new Tracked { Object = obj, Terrain = _scene.Terrains.FirstOrDefault(t => t.Object == obj), Box = Aabb.Empty };
            _tracked[obj] = tracked;
        }
        tracked.Seen = _sync;
        int version = tracked.Terrain?.Version ?? obj.Model.CollisionVersion;
        if (tracked.Model == obj.Model && tracked.Version == version && tracked.Mode == mode && tracked.World == world) return;

        var before = tracked.Box;
        bool sculpted = tracked.Terrain != null && tracked.Heights != null && tracked.World == world && tracked.Model == obj.Model;
        tracked.Model = obj.Model;
        tracked.Version = version;
        tracked.Mode = mode;
        tracked.World = world;
        tracked.Mirrored = world.Determinant < 0f;
        if (tracked.Terrain is { } terrain)
        {
            var half = new Vector3(terrain.Width * 0.5f, 0f, terrain.Depth * 0.5f);
            tracked.Box = new Aabb(obj.Position - half, obj.Position + half);
            var changed = sculpted ? Sculpted(terrain, tracked.Heights!) : tracked.Box;
            tracked.Heights = terrain.Heights.ToArray();
            if (!sculpted) MarkDirty(before);
            MarkDirty(changed);
            return;
        }

        // A scale of 0 has no inside, and no inverse
        tracked.Triangles = MathF.Abs(world.Determinant) < 1e-12f || mode == CollisionMode.Sphere ? null
            : mode == CollisionMode.Mesh ? obj.Model.GetMeshBvh() : obj.Model.GetBoxBvh();
        if (tracked.Triangles != null) tracked.Inverse = Matrix4.Invert(world);
        tracked.Box = obj.Model.Bounds.Transformed(world);
        if (mode == CollisionMode.Sphere)
        {
            var (center, radius) = Ball(tracked);
            tracked.Box = new Aabb(center - new Vector3(radius), center + new Vector3(radius));
        }
        MarkDirty(before);
        MarkDirty(tracked.Box);
    }

    /// <summary>The part of a terrain whose heights are no longer those of <paramref name="before"/>.</summary>
    private static Aabb Sculpted(Terrain terrain, float[] before)
    {
        var now = terrain.Heights;
        int stride = terrain.Resolution + 1;
        var corner = terrain.Object.Position - new Vector3(terrain.Width * 0.5f, 0f, terrain.Depth * 0.5f);
        var box = Aabb.Empty;
        for (int z = 0; z < stride; z++)
        {
            var row = now.Slice(z * stride, stride);
            var old = before.AsSpan(z * stride, stride);
            int first = row.CommonPrefixLength(old);
            if (first == stride) continue;
            int last = stride - 1;
            while (row[last] == old[last]) last--;
            // A point shapes the ground up to the points next to it
            box = box.Encapsulate(corner + new Vector3((first - 1) * terrain.CellWidth, 0f, (z - 1) * terrain.CellDepth));
            box = box.Encapsulate(corner + new Vector3((last + 1) * terrain.CellWidth, 0f, (z + 1) * terrain.CellDepth));
        }
        return box;
    }

    /// <summary>The same ball as the physics gives a sphere collider.</summary>
    private static (Vector3 center, float radius) Ball(Tracked tracked)
    {
        var bounds = tracked.Object.Model.Bounds;
        var scale = tracked.World.ExtractScale();
        var extents = bounds.Extents;
        float radius = MathF.Max(MathF.Abs(extents.X * scale.X), MathF.Max(MathF.Abs(extents.Y * scale.Y), MathF.Abs(extents.Z * scale.Z)));
        return (Vector3.TransformPosition(bounds.Center, tracked.World), radius);
    }

    private void MarkDirty(Aabb box)
    {
        if (!box.IsValid) return;
        foreach (var (volume, shaped) in _volumes)
        {
            // One column further: a tile also looks at the first columns of the next ones
            float tile = volume.CellSize * Size, more = volume.CellSize * 1.5f;
            int x0 = (int)MathF.Floor(Math.Clamp((box.Min.X - more - volume.Corner.X) / tile, -1f, shaped.TilesX));
            int x1 = (int)MathF.Floor(Math.Clamp((box.Max.X + more - volume.Corner.X) / tile, -1f, shaped.TilesX));
            int z0 = (int)MathF.Floor(Math.Clamp((box.Min.Z - more - volume.Corner.Z) / tile, -1f, shaped.TilesZ));
            int z1 = (int)MathF.Floor(Math.Clamp((box.Max.Z + more - volume.Corner.Z) / tile, -1f, shaped.TilesZ));
            for (int z = Math.Max(z0, 0); z <= Math.Min(z1, shaped.TilesZ - 1); z++)
            for (int x = Math.Max(x0, 0); x <= Math.Min(x1, shaped.TilesX - 1); x++)
            {
                shaped.Dirty[z * shaped.TilesX + x] = true;
                shaped.Any = true;
            }
        }
    }

    // ---- columns ---------------------------------------------------------------------------------------

    /// <summary>A stretch of a column: solid, or crossed by a surface on the way to the next column (world heights).</summary>
    private readonly record struct Band(int Column, float Low, float High);

    private readonly record struct Crossing(int Column, float Y, bool Up);

    /// <summary>What a thread needs to shape a tile.</summary>
    private sealed class Workspace
    {
        public readonly List<int> Hits = new();
        public readonly List<Crossing> Crossings = new();
        public readonly List<Band> Solids = new();
        public readonly List<Band> WallsX = new(), WallsZ = new();   // between a column and the next along x, along z
        public readonly List<Band> Extra = new();
        public readonly List<float> Tops = new();
        public readonly int[] First = new int[Side * Side + 1];      // of each column in Solids
    }

    private readonly ThreadLocal<Workspace> _workspace = new(() => new Workspace());

    private void Shape(FluidVolume volume, Shaped shaped)
    {
        var tiles = new List<int>();
        for (int i = 0; i < shaped.Dirty.Length; i++)
            if (shaped.Dirty[i]) tiles.Add(i);
        Array.Clear(shaped.Dirty);
        shaped.Any = false;
        TilesShaped += tiles.Count;

        // Only what reaches the changed tiles matters
        float size = volume.CellSize * Size, more = volume.CellSize * 1.5f;
        var area = Aabb.Empty;
        foreach (int i in tiles)
        {
            var corner = volume.Corner + new Vector3(i % shaped.TilesX * size, 0f, i / shaped.TilesX * size);
            area = area.Encapsulate(corner - new Vector3(more)).Encapsulate(corner + new Vector3(size + more));
        }
        var solids = _tracked.Values.Where(t => t.Box.Min.X <= area.Max.X && t.Box.Max.X >= area.Min.X &&
                                                t.Box.Min.Z <= area.Max.Z && t.Box.Max.Z >= area.Min.Z).ToArray();
        var columns = new FluidSpan[tiles.Count][][];
        void Work(int i) => columns[i] = Columns(volume, tiles[i] % shaped.TilesX, tiles[i] / shaped.TilesX, solids, _workspace.Value!);
        if (tiles.Count > 1 && volume.Multithreaded) Parallel.For(0, tiles.Count, Work);
        else for (int i = 0; i < tiles.Count; i++) Work(i);

        for (int i = 0; i < tiles.Count; i++)
        {
            int x0 = tiles[i] % shaped.TilesX * Size, z0 = tiles[i] / shaped.TilesX * Size;
            for (int z = 0; z < Math.Min(Size, volume.CellsZ - z0); z++)
            for (int x = 0; x < Math.Min(Size, volume.CellsX - x0); x++)
                volume.ChangeColumn(x0 + x, z0 + z, columns[i][z * Size + x]);
        }
        volume.PushAside();
    }

    /// <summary>The open spaces of every column of a tile.</summary>
    private static FluidSpan[][] Columns(FluidVolume volume, int tileX, int tileZ, Tracked[] solids, Workspace w)
    {
        float cell = volume.CellSize;
        float x0 = volume.Corner.X + (tileX * Size + MiddleX) * cell, z0 = volume.Corner.Z + (tileZ * Size + MiddleZ) * cell;
        var min = new Vector3(x0 - cell, float.MinValue, z0 - cell);
        var max = new Vector3(x0 + Side * cell, float.MaxValue, z0 + Side * cell);

        w.Solids.Clear();
        w.WallsX.Clear();
        w.WallsZ.Clear();
        foreach (var solid in solids)
        {
            var box = solid.Box;
            if (box.Min.X > max.X || box.Max.X < min.X || box.Min.Z > max.Z || box.Max.Z < min.Z) continue;
            if (solid.Terrain != null) AddTerrain(solid, x0, z0, cell, w);
            else if (solid.Mode == CollisionMode.Sphere) AddBall(solid, x0, z0, cell, w);
            else if (solid.Triangles != null) AddTriangles(solid, x0, z0, cell, min, max, w);
        }

        Merge(w);
        w.Extra.Clear();
        CloseWalls(w, w.WallsX, 1);
        CloseWalls(w, w.WallsZ, Side);
        if (w.Extra.Count > 0)
        {
            w.Solids.AddRange(w.Extra);
            Merge(w);
        }

        var result = new FluidSpan[Size * Size][];
        Span<FluidSpan> spans = stackalloc FluidSpan[FluidVolume.MaxLayers + 1];
        for (int z = 0; z < Size; z++)
        for (int x = 0; x < Size; x++)
        {
            int column = z * Side + x, count = 0;
            float floor = volume.Corner.Y;
            for (int i = w.First[column]; i < w.First[column + 1]; i++)
            {
                var solid = w.Solids[i];
                if (solid.Low - floor > SmallestGap) spans[count++] = new FluidSpan(floor, solid.Low);
                floor = MathF.Max(floor, solid.High);
                if (count == spans.Length) RemoveLowest(spans, ref count);
            }
            spans[count++] = new FluidSpan(floor);
            if (count == spans.Length) RemoveLowest(spans, ref count);
            result[z * Size + x] = spans[..count].ToArray();
        }
        return result;
    }

    /// <summary>One space too many: the lowest one (by height) is filled up. The one open to the sky always stays.</summary>
    private static void RemoveLowest(Span<FluidSpan> spans, ref int count)
    {
        int lowest = 0;
        for (int i = 1; i < count; i++)
            if (spans[i].Ceiling - spans[i].Floor < spans[lowest].Ceiling - spans[lowest].Floor) lowest = i;
        spans[(lowest + 1)..count].CopyTo(spans[lowest..]);
        count--;
    }

    private static void AddTerrain(Tracked solid, float x0, float z0, float cell, Workspace w)
    {
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            float px = x0 + x * cell, pz = z0 + z * cell;
            if (px < solid.Box.Min.X || px > solid.Box.Max.X || pz < solid.Box.Min.Z || pz > solid.Box.Max.Z) continue;
            w.Solids.Add(new Band(z * Side + x, float.MinValue, solid.Terrain!.GetHeight(px, pz)));
        }
    }

    private static void AddBall(Tracked solid, float x0, float z0, float cell, Workspace w)
    {
        var (center, radius) = Ball(solid);
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            float dx = x0 + x * cell - center.X, dz = z0 + z * cell - center.Z;
            float square = radius * radius - dx * dx - dz * dz;
            if (square <= 0f) continue;
            float half = MathF.Sqrt(square);
            w.Solids.Add(new Band(z * Side + x, center.Y - half, center.Y + half));
        }
    }

    private static void AddTriangles(Tracked solid, float x0, float z0, float cell, Vector3 min, Vector3 max, Workspace w)
    {
        // The triangles near this tile, looked up in the space of the model
        var near = new Aabb(new Vector3(min.X, solid.Box.Min.Y - 0.01f, min.Z), new Vector3(max.X, solid.Box.Max.Y + 0.01f, max.Z));
        w.Hits.Clear();
        solid.Triangles!.Query(near.Transformed(solid.Inverse), w.Hits);
        w.Crossings.Clear();
        foreach (int index in w.Hits)
        {
            var (a, b, c) = solid.Triangles.Triangle(index);
            a = Vector3.TransformPosition(a, solid.World);
            b = Vector3.TransformPosition(b, solid.World);
            c = Vector3.TransformPosition(c, solid.World);
            if (solid.Mirrored) (b, c) = (c, b);

            float lowX = MathF.Min(a.X, MathF.Min(b.X, c.X)), highX = MathF.Max(a.X, MathF.Max(b.X, c.X));
            float lowZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), highZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            if (lowX > max.X || highX < min.X || lowZ > max.Z || highZ < min.Z) continue;

            // Along each row of columns the triangle is a line: from (x, y) to (x, y)
            int first = Math.Max((int)MathF.Ceiling((lowZ - z0) / cell), 0), last = Math.Min((int)MathF.Floor((highZ - z0) / cell), Size);
            bool up = Vector3.Cross(b - a, c - a).Y > 0f;
            for (int row = first; row <= last; row++)
            {
                float z = z0 + row * cell;
                if (!Cut((a.Z, a.X, a.Y), (b.Z, b.X, b.Y), (c.Z, c.X, c.Y), z, out var from, out var to)) continue;
                AddWall(w.WallsX, from, to, x0, cell, row, along: true);
                int left = Math.Max((int)MathF.Ceiling((from.at - x0) / cell), 0), right = Math.Min((int)MathF.Ceiling((to.at - x0) / cell) - 1, Size);
                for (int x = left; x <= right; x++)
                    w.Crossings.Add(new Crossing(row * Side + x, At(from, to, x0 + x * cell), up));
            }
            first = Math.Max((int)MathF.Ceiling((lowX - x0) / cell), 0);
            last = Math.Min((int)MathF.Floor((highX - x0) / cell), Size);
            for (int line = first; line <= last; line++)
                if (Cut((a.X, a.Z, a.Y), (b.X, b.Z, b.Y), (c.X, c.Z, c.Y), x0 + line * cell, out var from, out var to))
                    AddWall(w.WallsZ, from, to, z0, cell, line, along: false);
        }

        // From the top down, a surface facing up goes into the solid and one facing down comes out of it
        w.Crossings.Sort((p, q) => p.Column != q.Column ? p.Column.CompareTo(q.Column) : p.Y != q.Y ? q.Y.CompareTo(p.Y) : q.Up.CompareTo(p.Up));
        for (int i = 0; i < w.Crossings.Count;)
        {
            int column = w.Crossings[i].Column;
            w.Tops.Clear();
            for (; i < w.Crossings.Count && w.Crossings[i].Column == column; i++)
            {
                var crossing = w.Crossings[i];
                if (crossing.Up) w.Tops.Add(crossing.Y);
                else if (w.Tops.Count == 0) w.Solids.Add(new Band(column, crossing.Y, crossing.Y + SheetThickness));
                else
                {
                    w.Solids.Add(new Band(column, crossing.Y, w.Tops[^1]));
                    w.Tops.RemoveAt(w.Tops.Count - 1);
                }
            }
            foreach (float top in w.Tops) w.Solids.Add(new Band(column, top - SheetThickness, top));
        }
    }

    /// <summary>Where a triangle meets the line <paramref name="line"/>: corners are (across the line, along it, height).</summary>
    private static bool Cut((float across, float along, float y) a, (float across, float along, float y) b,
        (float across, float along, float y) c, float line, out (float at, float y) from, out (float at, float y) to)
    {
        from = to = default;
        int count = 0;
        Edge(a, b, ref from, ref to);
        Edge(b, c, ref from, ref to);
        Edge(c, a, ref from, ref to);
        if (count < 2) return false;
        if (from.at > to.at) (from, to) = (to, from);
        return true;

        void Edge((float across, float along, float y) p, (float across, float along, float y) q, ref (float, float) first, ref (float, float) second)
        {
            // One end counts and the other does not, so a line through a corner still cuts exactly two edges
            if (p.across < line == q.across < line) return;
            // Always from the same end: triangles that share an edge get the same point
            if (p.across > q.across) (p, q) = (q, p);
            float t = (line - p.across) / (q.across - p.across);
            var point = (p.along + (q.along - p.along) * t, p.y + (q.y - p.y) * t);
            if (count++ == 0) first = point;
            else second = point;
        }
    }

    private static float At((float at, float y) from, (float at, float y) to, float at)
    {
        float length = to.at - from.at;
        return length < 1e-9f ? from.y : from.y + (to.y - from.y) * Math.Clamp((at - from.at) / length, 0f, 1f);
    }

    /// <summary>Notes the heights at which a surface stands between each column and the next.</summary>
    private static void AddWall(List<Band> walls, (float at, float y) from, (float at, float y) to, float start, float cell, int row, bool along)
    {
        if (row >= Size) return;   // the row belongs to the next tile
        int first = Math.Max((int)MathF.Floor((from.at - start) / cell), 0), last = Math.Min((int)MathF.Floor((to.at - start) / cell), Size - 1);
        for (int i = first; i <= last; i++)
        {
            float y0, y1;
            if (to.at - from.at < 1e-6f) (y0, y1) = (from.y, to.y);
            else (y0, y1) = (At(from, to, start + i * cell), At(from, to, start + (i + 1) * cell));
            walls.Add(new Band(along ? row * Side + i : i * Side + row, MathF.Min(y0, y1), MathF.Max(y0, y1)));
        }
    }

    /// <summary>Closes the columns whose way to the next one is crossed by a wall that neither of them has noticed.</summary>
    private static void CloseWalls(Workspace w, List<Band> walls, int next)
    {
        foreach (var wall in walls)
        {
            float low = wall.Low;
            int a = w.First[wall.Column], aEnd = w.First[wall.Column + 1];
            int b = w.First[wall.Column + next], bEnd = w.First[wall.Column + next + 1];
            // Up along the wall, over what is solid in either column
            while (low < wall.High - SheetThickness)
            {
                while (a < aEnd && w.Solids[a].High <= low) a++;
                while (b < bEnd && w.Solids[b].High <= low) b++;
                float solidA = a < aEnd ? w.Solids[a].Low : float.MaxValue, solidB = b < bEnd ? w.Solids[b].Low : float.MaxValue;
                if (solidA <= low) low = w.Solids[a].High;
                else if (solidB <= low) low = w.Solids[b].High;
                else
                {
                    float high = MathF.Min(wall.High, MathF.Min(solidA, solidB));
                    if (high - low > SheetThickness) w.Extra.Add(new Band(wall.Column, low, high));
                    low = high;
                }
            }
        }
    }

    /// <summary>Sorts the solid bands by column and height, joins those that touch, and finds the first of each column.</summary>
    private static void Merge(Workspace w)
    {
        w.Solids.Sort((p, q) => p.Column != q.Column ? p.Column.CompareTo(q.Column) : p.Low.CompareTo(q.Low));
        int count = 0;
        for (int i = 0; i < w.Solids.Count; i++)
        {
            var band = w.Solids[i];
            if (count > 0 && w.Solids[count - 1].Column == band.Column && band.Low <= w.Solids[count - 1].High)
                w.Solids[count - 1] = w.Solids[count - 1] with { High = MathF.Max(w.Solids[count - 1].High, band.High) };
            else w.Solids[count++] = band;
        }
        w.Solids.RemoveRange(count, w.Solids.Count - count);
        for (int column = 0, i = 0; column < w.First.Length; column++)
        {
            while (i < count && w.Solids[i].Column < column) i++;
            w.First[column] = i;
        }
    }
}
