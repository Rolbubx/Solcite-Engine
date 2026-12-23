using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Scripting;

namespace SolciteEngine.Core;

/// <summary>
/// A navigation mesh: where agents can walk, and the shortest way between two points. <see cref="Build"/> samples the
/// solid world (every object with a collider, the terrain...) on a grid, keeps the spots an agent of the given size can
/// stand on (slope, step height, headroom, distance from walls), merges them into rectangular polygons and links
/// neighbours. <see cref="FindPath"/> then runs A* over the polygons and pulls the result tight (funnel algorithm), so a
/// path is a few corners, not a trail of cells.
/// </summary>
public sealed class NavMesh
{
    // ---- layout ------------------------------------------------------------------------------------

    private struct Poly
    {
        public int Ix, Iz, Width, Depth;   // cells: a rectangle of the grid
        public float Y;                    // mean height of its cells
        public Vector3 Center;
    }

    private readonly struct Edge
    {
        public readonly int To;
        public readonly Vector3 Left, Right, Mid;   // the shared border, as seen when crossing it from this polygon

        public Edge(int to, Vector3 left, Vector3 right)
        {
            To = to;
            Left = left;
            Right = right;
            Mid = (left + right) * 0.5f;
        }
    }

    private const int East = 0, West = 1, North = 2, South = 3;
    private static readonly int[] DirX = { 1, -1, 0, 0 };
    private static readonly int[] DirZ = { 0, 0, 1, -1 };
    private static readonly int[] Opposite = { West, East, South, North };

    private readonly NavMeshSettings _settings;
    private readonly float _cell;
    private readonly float _originX, _originZ;
    private readonly int _nx, _nz;
    private readonly int[] _colStart;     // spans of column c: [_colStart[c], _colStart[c + 1])
    private readonly float[] _spanY;
    private readonly int[] _spanPoly;
    private readonly Poly[] _polys;
    private readonly Edge[][] _edges;

    private NavMesh(NavMeshSettings settings, float originX, float originZ, int nx, int nz, int[] colStart, float[] spanY,
        int[] spanPoly, Poly[] polys, Edge[][] edges)
    {
        _settings = settings;
        _cell = settings.CellSize;
        _originX = originX;
        _originZ = originZ;
        _nx = nx;
        _nz = nz;
        _colStart = colStart;
        _spanY = spanY;
        _spanPoly = spanPoly;
        _polys = polys;
        _edges = edges;
    }

    /// <summary>The settings this mesh was baked with.</summary>
    public NavMeshSettings Settings => _settings;

    /// <summary>Number of polygons (rectangles of cells).</summary>
    public int PolygonCount => _polys.Length;

    /// <summary>Number of walkable cells.</summary>
    public int CellCount => _spanY.Length;

    public bool IsEmpty => _polys.Length == 0;

    // ---- baking ------------------------------------------------------------------------------------

    /// <summary>Bakes the navigation mesh of everything solid in <paramref name="scene"/>.</summary>
    public static NavMesh Build(Scene scene, NavMeshSettings? settings = null) =>
        FromTriangles(CollectTriangles(scene), settings);

    /// <summary>
    /// Bakes a navigation mesh from world-space triangles (three vertices each, counter-clockwise seen from the side
    /// they face). <see cref="Build(Scene, NavMeshSettings?)"/> does this with the scene's colliders.
    /// </summary>
    public static NavMesh FromTriangles(IReadOnlyList<Vector3> triangles, NavMeshSettings? settings = null)
    {
        var s = settings == null ? new NavMeshSettings() : Copy(settings);
        s.Validate();
        return Bake(triangles, s);
    }

    private static NavMeshSettings Copy(NavMeshSettings s) => new()
    {
        CellSize = s.CellSize, AgentRadius = s.AgentRadius, AgentHeight = s.AgentHeight, MaxSlope = s.MaxSlope,
        StepHeight = s.StepHeight, MaxColumns = s.MaxColumns,
    };

    private static bool Solid(GameObject obj)
    {
        for (var o = obj; o != null; o = o.Parent)
            if (!o.Enabled) return false;
        if (obj.EditorOnly || obj.Overlay || obj.Collision == CollisionMode.None || obj.Model.Parts.Count == 0) return false;
        foreach (var script in obj.Scripts)
        {
            if (script is NavMeshAgent) return false;                                 // agents do not block their own mesh
            if (script is Rigidbody { IsKinematic: false } or Rigidbody { IsTrigger: true }) return false;   // it moves, or is not solid
        }
        return true;
    }

    private static List<Vector3> CollectTriangles(Scene scene)
    {
        var result = new List<Vector3>();
        foreach (var obj in scene.Traverse())
        {
            if (!Solid(obj)) continue;
            var bvh = obj.Collision == CollisionMode.Mesh ? obj.Model.GetMeshBvh() : obj.Model.GetBoxBvh();
            var world = obj.Transform.WorldMatrix;
            bool mirrored = world.Determinant < 0f;   // a negative scale turns the triangles inside out
            for (int i = 0; i < bvh.TriangleCount; i++)
            {
                var (a, b, c) = bvh.Triangle(i);
                a = Vector3.TransformPosition(a, world);
                b = Vector3.TransformPosition(b, world);
                c = Vector3.TransformPosition(c, world);
                result.Add(a);
                result.Add(mirrored ? c : b);
                result.Add(mirrored ? b : c);
            }
        }
        return result;
    }

    private static NavMesh Bake(IReadOnlyList<Vector3> tris, NavMeshSettings s)
    {
        float cell = s.CellSize;
        if (tris.Count < 3) return Empty(s);

        float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
        for (int i = 0; i < tris.Count; i++)
        {
            minX = MathF.Min(minX, tris[i].X);
            maxX = MathF.Max(maxX, tris[i].X);
            minZ = MathF.Min(minZ, tris[i].Z);
            maxZ = MathF.Max(maxZ, tris[i].Z);
        }
        int nx = (int)MathF.Ceiling((maxX - minX) / cell) + 1;
        int nz = (int)MathF.Ceiling((maxZ - minZ) / cell) + 1;
        if ((long)nx * nz > s.MaxColumns)
            throw new InvalidOperationException($"The world is too big for the navmesh ({nx} x {nz} cells): raise CellSize (now {cell}).");

        // 1. Sample the world: per grid column, the heights of the floors and the vertical bands taken by walls and ceilings.
        var floors = new List<float>?[nx * nz];
        var blocks = new List<(float lo, float hi)>?[nx * nz];
        float cosSlope = MathF.Cos(MathHelper.DegreesToRadians(s.MaxSlope));
        for (int t = 0; t + 2 < tris.Count; t += 3) Rasterize(tris[t], tris[t + 1], tris[t + 2], minX, minZ, nx, nz, cell, cosSlope, floors, blocks);

        // 2. Walkable spans: a floor with headroom and nothing in the way.
        var colStart = new int[nx * nz + 1];
        var heights = new List<float>();
        float stand = s.AgentHeight, step = s.StepHeight;
        for (int col = 0; col < nx * nz; col++)
        {
            var list = floors[col];
            if (list != null)
            {
                list.Sort();
                var merged = new List<float>(list.Count);
                foreach (var y in list)
                {
                    if (merged.Count > 0 && y - merged[^1] < 0.03f) merged[^1] = y;   // overlapping coplanar surfaces: one floor
                    else merged.Add(y);
                }
                for (int i = 0; i < merged.Count; i++)
                {
                    float y = merged[i];
                    if (i + 1 < merged.Count && merged[i + 1] - y < stand) continue;   // a ceiling too close above
                    bool blocked = false;
                    if (blocks[col] is { } bands)
                        foreach (var (lo, hi) in bands)
                            if (hi > y + step && lo < y + stand) { blocked = true; break; }
                    if (!blocked) heights.Add(y);
                }
            }
            colStart[col + 1] = heights.Count;
        }

        var spanY = heights.ToArray();
        var spanCol = ColumnOfSpans(colStart, spanY.Length);

        // 3. Keep away from walls and ledges: a span survives if it is at least AgentRadius from the nearest edge.
        if (s.AgentRadius > 0f && spanY.Length > 0)
        {
            var keep = Erosion(s, nx, nz, colStart, spanY, spanCol);
            Compact(keep, ref colStart, ref spanY, ref spanCol, nx * nz);
        }

        // 4. Neighbours (only when both sides agree they are linked), then rectangles, then the borders between them.
        var links = Link(nx, nz, colStart, spanY, spanCol, step);
        var spanPoly = new int[spanY.Length];
        var polys = BuildPolygons(minX, minZ, cell, nx, colStart, spanY, spanCol, links, spanPoly);
        var edges = BuildEdges(minX, minZ, cell, nx, spanY, spanCol, links, spanPoly, polys);
        return new NavMesh(s, minX, minZ, nx, nz, colStart, spanY, spanPoly, polys, edges);
    }

    private static NavMesh Empty(NavMeshSettings s) =>
        new(s, 0f, 0f, 0, 0, new int[1], Array.Empty<float>(), Array.Empty<int>(), Array.Empty<Poly>(), Array.Empty<Edge[]>());

    // ---- baking: sampling the triangles ---------------------------------------------------------------

    private static void Rasterize(Vector3 a, Vector3 b, Vector3 c, float originX, float originZ, int nx, int nz, float cell,
        float cosSlope, List<float>?[] floors, List<(float, float)>?[] blocks)
    {
        var n = Vector3.Cross(b - a, c - a);
        float length = n.Length;
        if (length < 1e-9f) return;
        n /= length;

        float tMinX = MathF.Min(a.X, MathF.Min(b.X, c.X)), tMaxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float tMinZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), tMaxZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
        float tMinY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), tMaxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));

        if (n.Y > cosSlope)
        {
            // A floor: its height at every cell centre it covers.
            int ix0 = Math.Max(0, (int)MathF.Ceiling((tMinX - originX) / cell - 0.5f));
            int ix1 = Math.Min(nx - 1, (int)MathF.Floor((tMaxX - originX) / cell - 0.5f));
            int iz0 = Math.Max(0, (int)MathF.Ceiling((tMinZ - originZ) / cell - 0.5f));
            int iz1 = Math.Min(nz - 1, (int)MathF.Floor((tMaxZ - originZ) / cell - 0.5f));
            for (int iz = iz0; iz <= iz1; iz++)
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    float px = originX + (ix + 0.5f) * cell, pz = originZ + (iz + 0.5f) * cell;
                    if (!Inside(a, b, c, px, pz)) continue;
                    float y = a.Y - (n.X * (px - a.X) + n.Z * (pz - a.Z)) / n.Y;
                    (floors[iz * nx + ix] ??= new List<float>()).Add(y);
                }
            return;
        }

        // Anything else (steep, vertical, facing down) takes up the space the agent would stand in. A cell is touched if its
        // centre is within half a cell of the triangle; the band is the triangle's height around there.
        float reach = cell * 0.5f;
        int bx0 = Math.Max(0, (int)MathF.Floor((tMinX - originX) / cell) - 1);
        int bx1 = Math.Min(nx - 1, (int)MathF.Ceiling((tMaxX - originX) / cell));
        int bz0 = Math.Max(0, (int)MathF.Floor((tMinZ - originZ) / cell) - 1);
        int bz1 = Math.Min(nz - 1, (int)MathF.Ceiling((tMaxZ - originZ) / cell));
        float absNy = MathF.Abs(n.Y);
        float tan = absNy < 0.2f ? float.MaxValue : MathF.Sqrt(MathF.Max(0f, 1f - n.Y * n.Y)) / absNy;
        for (int iz = bz0; iz <= bz1; iz++)
            for (int ix = bx0; ix <= bx1; ix++)
            {
                float px = originX + (ix + 0.5f) * cell, pz = originZ + (iz + 0.5f) * cell;
                float distance = Inside(a, b, c, px, pz) ? 0f : MathF.Min(Distance(a, b, px, pz), MathF.Min(Distance(b, c, px, pz), Distance(c, a, px, pz)));
                if (distance > reach) continue;
                float lo = tMinY, hi = tMaxY;
                if (tan != float.MaxValue)
                {
                    float y = a.Y - (n.X * (px - a.X) + n.Z * (pz - a.Z)) / n.Y;
                    float spread = (reach + distance) * tan + 0.01f;
                    lo = MathF.Max(tMinY, y - spread);
                    hi = MathF.Min(tMaxY, y + spread);
                }
                (blocks[iz * nx + ix] ??= new List<(float, float)>()).Add((lo, hi));
            }
    }

    private static bool Inside(Vector3 a, Vector3 b, Vector3 c, float x, float z)
    {
        float d1 = (b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X);
        float d2 = (c.X - b.X) * (z - b.Z) - (c.Z - b.Z) * (x - b.X);
        float d3 = (a.X - c.X) * (z - c.Z) - (a.Z - c.Z) * (x - c.X);
        const float eps = 1e-6f;
        return (d1 >= -eps && d2 >= -eps && d3 >= -eps) || (d1 <= eps && d2 <= eps && d3 <= eps);
    }

    private static float Distance(Vector3 a, Vector3 b, float x, float z)
    {
        float dx = b.X - a.X, dz = b.Z - a.Z;
        float lengthSq = dx * dx + dz * dz;
        float t = lengthSq < 1e-12f ? 0f : Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / lengthSq, 0f, 1f);
        float ex = a.X + dx * t - x, ez = a.Z + dz * t - z;
        return MathF.Sqrt(ex * ex + ez * ez);
    }

    // ---- baking: spans, erosion, links -----------------------------------------------------------------

    private static int[] ColumnOfSpans(int[] colStart, int count)
    {
        var result = new int[count];
        for (int col = 0; col + 1 < colStart.Length; col++)
            for (int i = colStart[col]; i < colStart[col + 1]; i++) result[i] = col;
        return result;
    }

    /// <summary>The span in column <paramref name="col"/> closest in height to <paramref name="y"/> and within <paramref name="step"/>, or -1.</summary>
    private static int NearestSpan(int[] colStart, float[] spanY, int col, float y, float step)
    {
        int best = -1;
        float bestDelta = step + 1e-4f;
        for (int i = colStart[col]; i < colStart[col + 1]; i++)
        {
            float delta = MathF.Abs(spanY[i] - y);
            if (delta <= bestDelta) { bestDelta = delta; best = i; }
        }
        return best;
    }

    private static bool[] Erosion(NavMeshSettings s, int nx, int nz, int[] colStart, float[] spanY, int[] spanCol)
    {
        int count = spanY.Length;
        var distance = new float[count];
        var queue = new PriorityQueue<int, float>();
        for (int i = 0; i < count; i++)
        {
            distance[i] = float.MaxValue;
            int ix = spanCol[i] % nx, iz = spanCol[i] / nx;
            for (int dz = -1; dz <= 1 && distance[i] != 0f; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int jx = ix + dx, jz = iz + dz;
                    if (jx < 0 || jz < 0 || jx >= nx || jz >= nz || NearestSpan(colStart, spanY, jz * nx + jx, spanY[i], s.StepHeight) < 0)
                    {
                        distance[i] = 0f;
                        queue.Enqueue(i, 0f);
                        break;
                    }
                }
        }

        // Distance (in cells) to the nearest edge, spread over the walkable graph.
        while (queue.TryDequeue(out int current, out float d))
        {
            if (d > distance[current]) continue;
            int ix = spanCol[current] % nx, iz = spanCol[current] / nx;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int jx = ix + dx, jz = iz + dz;
                    if (jx < 0 || jz < 0 || jx >= nx || jz >= nz) continue;
                    int j = NearestSpan(colStart, spanY, jz * nx + jx, spanY[current], s.StepHeight);
                    if (j < 0) continue;
                    float next = d + (dx != 0 && dz != 0 ? 1.4142135f : 1f);
                    if (next < distance[j]) { distance[j] = next; queue.Enqueue(j, next); }
                }
        }

        var keep = new bool[count];
        for (int i = 0; i < count; i++) keep[i] = (distance[i] + 0.5f) * s.CellSize >= s.AgentRadius;
        return keep;
    }

    private static void Compact(bool[] keep, ref int[] colStart, ref float[] spanY, ref int[] spanCol, int columns)
    {
        var newStart = new int[columns + 1];
        var heights = new List<float>();
        for (int col = 0; col < columns; col++)
        {
            for (int i = colStart[col]; i < colStart[col + 1]; i++)
                if (keep[i]) heights.Add(spanY[i]);
            newStart[col + 1] = heights.Count;
        }
        colStart = newStart;
        spanY = heights.ToArray();
        spanCol = ColumnOfSpans(colStart, spanY.Length);
    }

    private static int[] Link(int nx, int nz, int[] colStart, float[] spanY, int[] spanCol, float step)
    {
        int count = spanY.Length;
        var best = new int[count * 4];
        for (int i = 0; i < count; i++)
        {
            int ix = spanCol[i] % nx, iz = spanCol[i] / nx;
            for (int d = 0; d < 4; d++)
            {
                int jx = ix + DirX[d], jz = iz + DirZ[d];
                best[i * 4 + d] = jx < 0 || jz < 0 || jx >= nx || jz >= nz ? -1 : NearestSpan(colStart, spanY, jz * nx + jx, spanY[i], step);
            }
        }
        var links = new int[count * 4];
        for (int i = 0; i < count; i++)
            for (int d = 0; d < 4; d++)
            {
                int j = best[i * 4 + d];
                links[i * 4 + d] = j >= 0 && best[j * 4 + Opposite[d]] == i ? j : -1;
            }
        return links;
    }

    // ---- baking: polygons and their borders ------------------------------------------------------------

    private static Poly[] BuildPolygons(float originX, float originZ, float cell, int nx, int[] colStart, float[] spanY, int[] spanCol,
        int[] links, int[] spanPoly)
    {
        const float flat = 0.1f;   // cells in one rectangle differ in height by less than this
        Array.Fill(spanPoly, -1);
        var polys = new List<Poly>();
        for (int seed = 0; seed < spanY.Length; seed++)
        {
            if (spanPoly[seed] >= 0) continue;
            float y0 = spanY[seed];
            bool Free(int j) => j >= 0 && spanPoly[j] < 0 && MathF.Abs(spanY[j] - y0) <= flat;

            // Grow east along the row, then north row by row while the whole row above fits.
            var row = new List<int> { seed };
            for (int cur = seed; ;)
            {
                int next = links[cur * 4 + East];
                if (!Free(next)) break;
                row.Add(next);
                cur = next;
            }
            var rows = new List<int[]> { row.ToArray() };
            while (true)
            {
                var top = rows[^1];
                var above = new int[top.Length];
                bool fits = true;
                for (int k = 0; k < top.Length && fits; k++)
                {
                    int j = links[top[k] * 4 + North];
                    fits = Free(j) && (k == 0 || links[above[k - 1] * 4 + East] == j);
                    above[k] = j;
                }
                if (!fits) break;
                rows.Add(above);
            }

            int id = polys.Count;
            float sum = 0f;
            int cells = 0;
            foreach (var r in rows)
                foreach (int j in r) { spanPoly[j] = id; sum += spanY[j]; cells++; }
            int ix = spanCol[seed] % nx, iz = spanCol[seed] / nx;
            float y = sum / cells;
            polys.Add(new Poly
            {
                Ix = ix, Iz = iz, Width = rows[0].Length, Depth = rows.Count, Y = y,
                Center = new Vector3(originX + (ix + rows[0].Length * 0.5f) * cell, y, originZ + (iz + rows.Count * 0.5f) * cell),
            });
        }
        return polys.ToArray();
    }

    private static Edge[][] BuildEdges(float originX, float originZ, float cell, int nx, float[] spanY, int[] spanCol, int[] links,
        int[] spanPoly, Poly[] polys)
    {
        // For every ordered pair of touching polygons: the stretch of border they share and its mean height.
        var found = new Dictionary<long, (float lo, float hi, float fixedAt, float ySum, int count, int dir)>();
        for (int i = 0; i < spanY.Length; i++)
        {
            int ix = spanCol[i] % nx, iz = spanCol[i] / nx;
            for (int d = 0; d < 4; d++)
            {
                int j = links[i * 4 + d];
                if (j < 0 || spanPoly[j] == spanPoly[i]) continue;
                float fixedAt, lo, hi;
                if (d == East || d == West)
                {
                    fixedAt = originX + (d == East ? ix + 1 : ix) * cell;
                    lo = originZ + iz * cell;
                }
                else
                {
                    fixedAt = originZ + (d == North ? iz + 1 : iz) * cell;
                    lo = originX + ix * cell;
                }
                hi = lo + cell;
                long key = ((long)spanPoly[i] << 32) | (uint)spanPoly[j];
                float y = (spanY[i] + spanY[j]) * 0.5f;
                found[key] = found.TryGetValue(key, out var e)
                    ? (MathF.Min(e.lo, lo), MathF.Max(e.hi, hi), fixedAt, e.ySum + y, e.count + 1, e.dir)
                    : (lo, hi, fixedAt, y, 1, d);
            }
        }

        var lists = new List<Edge>[polys.Length];
        foreach (var (key, e) in found)
        {
            int from = (int)(key >> 32), to = (int)(key & 0xFFFFFFFF);
            float y = e.ySum / e.count;
            Vector3 p0, p1;
            if (e.dir == East || e.dir == West)
            {
                p0 = new Vector3(e.fixedAt, y, e.lo);
                p1 = new Vector3(e.fixedAt, y, e.hi);
            }
            else
            {
                p0 = new Vector3(e.lo, y, e.fixedAt);
                p1 = new Vector3(e.hi, y, e.fixedAt);
            }
            // Seen crossing in direction n, the "left" end is the one with a positive cross product.
            float nx2 = DirX[e.dir], nz2 = DirZ[e.dir];
            var mid = (p0 + p1) * 0.5f;
            bool p0Left = nx2 * (p0.Z - mid.Z) - nz2 * (p0.X - mid.X) > 0f;
            (lists[from] ??= new List<Edge>()).Add(p0Left ? new Edge(to, p0, p1) : new Edge(to, p1, p0));
        }
        return lists.Select(l => l?.ToArray() ?? Array.Empty<Edge>()).ToArray();
    }

    // ---- queries -----------------------------------------------------------------------------------

    /// <summary>
    /// The point of the mesh closest to <paramref name="position"/> within <paramref name="maxDistance"/> (metres), or false
    /// if there is none: the way to put an object on the mesh, or to ask whether a spot is on it.
    /// </summary>
    public bool TryGetNearestPoint(Vector3 position, out Vector3 point, float maxDistance = 1f) =>
        TryFindSpan(position, maxDistance, out _, out point);

    /// <summary>True if <paramref name="position"/> is on the mesh (within <paramref name="tolerance"/> metres of a walkable cell).</summary>
    public bool IsOnMesh(Vector3 position, float tolerance = 0.2f) => TryFindSpan(position, tolerance, out _, out _);

    /// <summary>A random point of the mesh (null if it is empty): where to send a wandering agent.</summary>
    public Vector3? RandomPoint(Random? random = null)
    {
        if (_spanY.Length == 0) return null;
        random ??= Random.Shared;
        int i = random.Next(_spanY.Length);
        int col = SpanColumn(i);
        float x = _originX + (col % _nx + (float)random.NextDouble()) * _cell;
        float z = _originZ + (col / _nx + (float)random.NextDouble()) * _cell;
        return new Vector3(x, _spanY[i], z);
    }

    private int SpanColumn(int span)
    {
        int lo = 0, hi = _colStart.Length - 1;   // the column c with _colStart[c] <= span < _colStart[c + 1]
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (_colStart[mid] <= span) lo = mid; else hi = mid;
        }
        while (_colStart[lo + 1] <= span) lo++;
        return lo;
    }

    private bool TryFindSpan(Vector3 position, float maxDistance, out int span, out Vector3 point)
    {
        span = -1;
        point = position;
        if (_polys.Length == 0) return false;
        int cx = (int)MathF.Floor((position.X - _originX) / _cell), cz = (int)MathF.Floor((position.Z - _originZ) / _cell);
        int reach = (int)MathF.Ceiling(maxDistance / _cell);
        float bestSq = maxDistance * maxDistance;
        for (int iz = Math.Max(0, cz - reach); iz <= Math.Min(_nz - 1, cz + reach); iz++)
            for (int ix = Math.Max(0, cx - reach); ix <= Math.Min(_nx - 1, cx + reach); ix++)
            {
                int col = iz * _nx + ix;
                float x0 = _originX + ix * _cell, z0 = _originZ + iz * _cell;
                float qx = Math.Clamp(position.X, x0, x0 + _cell), qz = Math.Clamp(position.Z, z0, z0 + _cell);
                float horizontalSq = (qx - position.X) * (qx - position.X) + (qz - position.Z) * (qz - position.Z);
                for (int i = _colStart[col]; i < _colStart[col + 1]; i++)
                {
                    float dy = _spanY[i] - position.Y;
                    float sq = horizontalSq + dy * dy;
                    if (sq > bestSq) continue;
                    bestSq = sq;
                    span = i;
                    point = new Vector3(qx, _spanY[i], qz);
                }
            }
        return span >= 0;
    }

    /// <summary>
    /// The shortest walkable path from <paramref name="start"/> to <paramref name="goal"/>. Both are moved onto the mesh
    /// first (if one is within <paramref name="snapDistance"/> metres; otherwise the path fails). When the goal cannot be
    /// reached the path is <see cref="NavPathStatus.Partial"/> and ends at the reachable point closest to it.
    /// </summary>
    public NavPath FindPath(Vector3 start, Vector3 goal, float snapDistance = 2f)
    {
        if (!TryFindSpan(start, snapDistance, out int startSpan, out var from) ||
            !TryFindSpan(goal, snapDistance, out int goalSpan, out var to)) return NavPath.None;

        int startPoly = _spanPoly[startSpan], goalPoly = _spanPoly[goalSpan];
        if (startPoly == goalPoly) return new NavPath(NavPathStatus.Complete, new[] { from, to });

        // A* over the polygons; a node's position is where the path enters it.
        int count = _polys.Length;
        var cost = new float[count];
        var parent = new int[count];
        var parentEdge = new int[count];
        var entry = new Vector3[count];
        var closed = new bool[count];
        Array.Fill(cost, float.MaxValue);
        Array.Fill(parent, -1);
        cost[startPoly] = 0f;
        entry[startPoly] = from;
        var open = new PriorityQueue<int, float>();
        open.Enqueue(startPoly, (to - from).Length);

        int closest = startPoly;
        float closestDistance = (to - from).Length;
        bool reached = false;
        while (open.TryDequeue(out int current, out _))
        {
            if (closed[current]) continue;
            closed[current] = true;
            if (current == goalPoly) { reached = true; break; }

            float remaining = (to - entry[current]).Length;
            if (remaining < closestDistance) { closestDistance = remaining; closest = current; }

            var edges = _edges[current];
            for (int e = 0; e < edges.Length; e++)
            {
                int next = edges[e].To;
                if (closed[next]) continue;
                float g = cost[current] + (edges[e].Mid - entry[current]).Length;
                if (g >= cost[next]) continue;
                cost[next] = g;
                parent[next] = current;
                parentEdge[next] = e;
                entry[next] = edges[e].Mid;
                open.Enqueue(next, g + (to - edges[e].Mid).Length);
            }
        }

        int last = reached ? goalPoly : closest;
        var end = reached ? to : ClosestInPolygon(_polys[last], to);
        var chain = new List<int>();
        for (int p = last; p >= 0; p = parent[p]) chain.Add(p);
        chain.Reverse();

        var portals = new List<(Vector3 left, Vector3 right)> { (from, from) };
        for (int i = 1; i < chain.Count; i++)
        {
            var edge = _edges[chain[i - 1]][parentEdge[chain[i]]];
            portals.Add((edge.Left, edge.Right));
        }
        portals.Add((end, end));
        return new NavPath(reached ? NavPathStatus.Complete : NavPathStatus.Partial, Funnel(portals));
    }

    private Vector3 ClosestInPolygon(Poly poly, Vector3 point)
    {
        float x0 = _originX + poly.Ix * _cell, z0 = _originZ + poly.Iz * _cell;
        return new Vector3(Math.Clamp(point.X, x0, x0 + poly.Width * _cell), poly.Y, Math.Clamp(point.Z, z0, z0 + poly.Depth * _cell));
    }

    /// <summary>The simple stupid funnel algorithm: the tightest string through the portals.</summary>
    private static List<Vector3> Funnel(List<(Vector3 left, Vector3 right)> portals)
    {
        static float Area2(Vector3 a, Vector3 b, Vector3 c) => (c.X - a.X) * (b.Z - a.Z) - (b.X - a.X) * (c.Z - a.Z);
        static bool Same(Vector3 a, Vector3 b) => MathF.Abs(a.X - b.X) < 1e-6f && MathF.Abs(a.Z - b.Z) < 1e-6f;

        var path = new List<Vector3>();
        var apex = portals[0].left;
        var left = apex;
        var right = apex;
        int apexIndex = 0, leftIndex = 0, rightIndex = 0;
        path.Add(apex);

        for (int i = 1; i < portals.Count; i++)
        {
            var newLeft = portals[i].left;
            var newRight = portals[i].right;

            if (Area2(apex, right, newRight) <= 0f)
            {
                if (Same(apex, right) || Area2(apex, left, newRight) > 0f)
                {
                    right = newRight;
                    rightIndex = i;
                }
                else
                {
                    path.Add(left);
                    apex = left;
                    apexIndex = leftIndex;
                    left = right = apex;
                    leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }

            if (Area2(apex, left, newLeft) >= 0f)
            {
                if (Same(apex, left) || Area2(apex, right, newLeft) < 0f)
                {
                    left = newLeft;
                    leftIndex = i;
                }
                else
                {
                    path.Add(right);
                    apex = right;
                    apexIndex = rightIndex;
                    left = right = apex;
                    leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
        }

        var goal = portals[^1].left;
        if (path.Count == 0 || !Same(path[^1], goal) || MathF.Abs(path[^1].Y - goal.Y) > 1e-4f) path.Add(goal);
        return path;
    }

    // ---- showing it --------------------------------------------------------------------------------

    /// <summary>The outline of every polygon as lines slightly above the floor, to draw in an unlit object (see NavMeshSurface.ShowMesh).</summary>
    public Mesh CreateDebugMesh()
    {
        var vertices = new List<Vertex>();
        var indices = new List<uint>();
        var color = new Vector4(0.1f, 0.75f, 1f, 1f);
        foreach (var poly in _polys)
        {
            float x0 = _originX + poly.Ix * _cell, z0 = _originZ + poly.Iz * _cell;
            float x1 = x0 + poly.Width * _cell, z1 = z0 + poly.Depth * _cell, y = poly.Y + 0.05f;
            uint first = (uint)vertices.Count;
            foreach (var p in new[] { new Vector3(x0, y, z0), new Vector3(x1, y, z0), new Vector3(x1, y, z1), new Vector3(x0, y, z1) })
                vertices.Add(new Vertex(p, Vector3.UnitY, Vector2.Zero, color));
            for (uint k = 0; k < 4; k++) { indices.Add(first + k); indices.Add(first + (k + 1) % 4); }
        }
        if (vertices.Count == 0) vertices.Add(new Vertex(Vector3.Zero, Vector3.UnitY, Vector2.Zero));
        return new Mesh(vertices.ToArray(), indices.ToArray(), PrimitiveType.Lines);
    }
}
