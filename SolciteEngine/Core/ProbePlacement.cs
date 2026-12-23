using OpenTK.Mathematics;
using SolciteEngine.Utils;

namespace SolciteEngine.Core;

/// <summary>
/// Finds where a probe of an <see cref="IrradianceVolume"/> or of SAAIL can stand. A probe inside a wall (or against one) sees through
/// its back faces, which are not drawn: it gathers the light of the other side and spreads it along the corners of a dark
/// room. Rays against the scene's triangles tell when that is so; the probe then moves to the closest free place around
/// its point of the grid, or is left out if there is none.
/// </summary>
internal sealed class ProbePlacement
{
    /// <summary>How close to a surface the probes' pictures start: less than <see cref="LeastClearance"/>, even in the corners of a face.</summary>
    public const float CaptureNear = 0.02f;

    /// <summary>The furthest a probe moves along each axis, as a share of the distance between probes.</summary>
    public const float MaxShift = 0.45f;

    private const float Clearance = 0.2f;        // wanted distance to the closest surface, in metres
    private const float LeastClearance = 0.04f;  // accepted when nothing better is around
    private const int Rays = 64;
    private const int MostBackFaces = Rays / 4;  // more rays than this ending on a back face = inside something
    private const float Skin = 0.01f;            // rays start this far back, or a surface the probe lies on is missed

    private static readonly Vector3[] Directions = SphereDirections();
    private static readonly Vector3[] Shifts = GridShifts();

    private readonly record struct Shape(TriangleBvh Bvh, Matrix4 ToLocal, Aabb Bounds, bool OneSided, bool Mirrored);

    private readonly List<(GameObject Object, Terrain? Terrain, Aabb Bounds)> _solid = new();

    // What is close to the probe being placed
    private readonly List<Shape> _shapes = new();
    private readonly List<Terrain> _terrains = new();

    /// <summary>Collects what stands in and around the box of <paramref name="volume"/>.</summary>
    public ProbePlacement(IrradianceVolume volume, IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains)
        : this(BoxAround(volume), objects, terrains) { }

    private static Aabb BoxAround(IrradianceVolume volume)
    {
        volume.GetBox(out var min, out var max);
        var counts = volume.ProbeCounts;
        var cell = (max - min) / new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1);
        return new Aabb(min - cell, max + cell);
    }

    /// <summary>Collects what stands in <paramref name="near"/>: the box of the probes, and a cell more on every side.</summary>
    public ProbePlacement(Aabb near, IReadOnlyList<GameObject> objects, IReadOnlyList<Terrain> terrains)
    {
        foreach (var obj in objects)
        {
            // The same objects as in the probes' pictures, except those whose triangles move away from their mesh
            if (!obj.Visible || obj.Overlay || obj.EditorOnly || obj.IsTransparent || obj.Model.Skeleton != null) continue;
            var terrain = terrains.FirstOrDefault(t => t.Object == obj);
            var bounds = obj.Bounds;
            if (terrain != null) bounds = new Aabb(new Vector3(bounds.Min.X, -1e9f, bounds.Min.Z), bounds.Max);   // solid all the way down
            if (!bounds.Intersects(near)) continue;
            _solid.Add((obj, terrain, bounds));
        }
    }

    /// <summary>
    /// A hash of what stands within a cell of <paramref name="point"/>: while it stays the same, so does what
    /// <see cref="Find"/> answers. Lights and far objects do not change it.
    /// </summary>
    public int HashAround(Vector3 point, Vector3 cell)
    {
        var hash = new HashCode();
        var near = new Aabb(point - cell, point + cell);
        foreach (var (obj, _, bounds) in _solid)
        {
            if (!bounds.Intersects(near)) continue;
            hash.Add(obj.Id);
            hash.Add(obj.CullFace);
            hash.Add(obj.Transform.WorldMatrix);
            foreach (var part in obj.Model.Parts) hash.Add(part.Mesh.GeometryKey);
        }
        return hash.ToHashCode();
    }

    /// <summary>Picks the shapes within a cell of <paramref name="point"/>: what is further only matters to other probes.</summary>
    private void Gather(Vector3 point, Vector3 cell)
    {
        _shapes.Clear();
        _terrains.Clear();
        var near = new Aabb(point - cell, point + cell);
        foreach (var (obj, terrain, bounds) in _solid)
        {
            if (!bounds.Intersects(near)) continue;
            if (terrain != null)
            {
                _terrains.Add(terrain);   // its height is enough, and sculpting it needs no new triangle tree
                continue;
            }
            var world = obj.Transform.WorldMatrix;
            float determinant = world.Determinant;
            if (MathF.Abs(determinant) < 1e-12f) continue;
            _shapes.Add(new Shape(obj.Model.GetMeshBvh(), Matrix4.Invert(world), bounds, obj.CullFace, determinant < 0f));
        }
    }

    /// <summary>
    /// The shift from <paramref name="point"/> to the place the probe should stand, or null if everything around is solid.
    /// The smallest shift towards <paramref name="middle"/> (of the box) wins, then the smallest other one: from the corner
    /// of a room, the way out can be shorter than the way in.
    /// </summary>
    public Vector3? Find(Vector3 point, Vector3 cell, Vector3 middle)
    {
        Gather(point, cell);
        float wanted = MathF.Min(Clearance, MathF.Min(cell.X, MathF.Min(cell.Y, cell.Z)) * 0.25f);
        if (ClearanceAt(point, wanted) >= wanted) return Vector3.Zero;

        // The shifts towards +x +y +z come first: turned towards the middle of the box
        var inwards = new Vector3(point.X > middle.X ? -1f : 1f, point.Y > middle.Y ? -1f : 1f, point.Z > middle.Z ? -1f : 1f);
        Vector3? best = null;
        float bestClearance = LeastClearance;
        foreach (var step in Shifts)
        {
            var shift = step * inwards * cell;
            float clearance = ClearanceAt(point + shift, wanted);
            if (clearance >= wanted) return shift;
            if (clearance <= bestClearance) continue;
            best = shift;
            bestClearance = clearance;
        }
        return best;
    }

    /// <summary>Distance from <paramref name="p"/> to the closest surface, at most <paramref name="enough"/>; below 0 inside something solid.</summary>
    private float ClearanceAt(Vector3 p, float enough)
    {
        float closest = enough;
        foreach (var terrain in _terrains)
        {
            var origin = terrain.Object.Position;
            if (MathF.Abs(p.X - origin.X) > terrain.Width * 0.5f || MathF.Abs(p.Z - origin.Z) > terrain.Depth * 0.5f) continue;
            closest = MathF.Min(closest, p.Y - terrain.GetHeight(p.X, p.Z));
        }
        if (closest < 0f) return -1f;

        int back = 0;
        foreach (var direction in Directions)
        {
            float distance = float.MaxValue;
            bool behind = false;
            var ray = new Ray(p - direction * Skin, direction);
            foreach (var shape in _shapes)
            {
                if (!shape.Bounds.IntersectRay(ray, out _)) continue;
                var origin = Vector3.TransformPosition(ray.Origin, shape.ToLocal);
                var along = Vector3.TransformVector(ray.Direction, shape.ToLocal);
                if (!shape.Bvh.Raycast(origin, along, out float d, out bool front) || d >= distance) continue;
                distance = d;
                behind = shape.OneSided && front == shape.Mirrored;
            }
            if (behind && ++back > MostBackFaces) return -1f;
            closest = MathF.Min(closest, MathF.Max(distance - Skin, 0f));
        }
        return closest;
    }

    /// <summary>Directions spread evenly over the sphere (a Fibonacci spiral).</summary>
    private static Vector3[] SphereDirections()
    {
        var result = new Vector3[Rays];
        for (int i = 0; i < Rays; i++)
        {
            float y = 1f - (2f * i + 1f) / Rays, around = i * 2.3999632f, r = MathF.Sqrt(1f - y * y);
            result[i] = new Vector3(MathF.Cos(around) * r, y, MathF.Sin(around) * r);
        }
        return result;
    }

    /// <summary>The places to try, in cells: three distances along the 26 directions to the neighbours. Those without a negative part come first, each group closest first.</summary>
    private static Vector3[] GridShifts()
    {
        var result = new List<Vector3>();
        for (int distance = 1; distance <= 3; distance++)
            for (int z = 1; z >= -1; z--)
                for (int y = 1; y >= -1; y--)
                    for (int x = 1; x >= -1; x--)
                        if (x != 0 || y != 0 || z != 0) result.Add(new Vector3(x, y, z) * (MaxShift * distance / 3f));
        return result.OrderBy(s => MathF.Min(s.X, MathF.Min(s.Y, s.Z)) < 0f).ThenBy(s => s.LengthSquared).ToArray();
    }
}
