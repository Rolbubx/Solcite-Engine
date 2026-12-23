using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Levels of detail for foliage. Leaves are many small separate cards that no edge collapse can simplify, so each level
/// instead keeps half as many of them and enlarges those it keeps, to cover the same area.
/// </summary>
internal static class FoliageLod
{
    private const int MinCards = 64;            // fewer is not a crown
    private const int MaxCardTriangles = 64;
    private const float MaxCardSize = 0.25f;    // of the mesh's size
    private const int MaxLevels = 5;
    private const int MinKeptCards = 32;

    /// <summary>The constants a cached build depends on (<see cref="MeshLodCache"/>).</summary>
    internal static void WriteSettings(BinaryWriter writer)
    {
        writer.Write(MinCards);
        writer.Write(MaxCardTriangles);
        writer.Write(MaxCardSize);
        writer.Write(MaxLevels);
        writer.Write(MinKeptCards);
    }

    private sealed class Card
    {
        public readonly List<int> Triangles = new();   // first index of each
        public Vector3 Center;
        public float Area;
        public uint Order;
    }

    /// <summary>The levels of a mesh of leaves, or null when it is not one (it is then simplified like any other).</summary>
    public static MeshLod[]? TryBuild(Vertex[] vertices, uint[] indices)
    {
        var cards = FindCards(vertices, indices, out var solid, out float size);
        if (cards == null) return null;

        // Spread the cards to keep evenly through the crown: order them along a space filling curve, then take them by
        // reversed bits of their rank, so any first N of the result come from all over, and each level is part of the last
        var min = cards.Aggregate(cards[0].Center, (m, c) => Vector3.ComponentMin(m, c.Center));
        var max = cards.Aggregate(cards[0].Center, (m, c) => Vector3.ComponentMax(m, c.Center));
        var cell = 1023f / MathF.Max(MathF.Max(max.X - min.X, max.Y - min.Y), MathF.Max(max.Z - min.Z, 1e-6f));
        cards.Sort((a, b) => Morton((a.Center - min) * cell).CompareTo(Morton((b.Center - min) * cell)));
        for (int i = 0; i < cards.Count; i++) cards[i].Order = ReverseBits((uint)i);
        cards.Sort((a, b) => a.Order.CompareTo(b.Order));

        float total = cards.Sum(c => c.Area);
        float cardSize = MathF.Sqrt(total / cards.Count);
        var levels = new List<MeshLod>();
        for (int level = 1; level <= MaxLevels; level++)
        {
            int keep = cards.Count >> level;
            if (keep < MinKeptCards) break;

            float grow = MathF.Sqrt(total / cards.Take(keep).Sum(c => c.Area));
            var extra = new List<Vertex>();
            var sources = new List<int>();
            var result = new List<uint>(solid);   // trunk and branches sharing the mesh stay as they are
            var moved = new Dictionary<uint, uint>();
            foreach (var card in cards.Take(keep))
                foreach (int t in card.Triangles)
                    for (int k = 0; k < 3; k++)
                    {
                        uint source = indices[t + k];
                        if (!moved.TryGetValue(source, out uint copy))
                        {
                            var vertex = vertices[source];
                            vertex.Position = card.Center + (vertex.Position - card.Center) * grow;
                            copy = (uint)(vertices.Length + extra.Count);
                            extra.Add(vertex);
                            sources.Add((int)source);
                            moved[source] = copy;
                        }
                        result.Add(copy);
                    }

            // Distance decides: level 1 once a leaf is about 5 pixels, then each level at half that size
            levels.Add(new MeshLod(result.ToArray(), 0.2f * cardSize * (1 << (level - 1)))
            {
                ExtraVertices = extra.ToArray(),
                ExtraSources = sources.ToArray(),
            });
        }
        return levels.Count > 0 ? levels.ToArray() : null;
    }

    /// <summary>
    /// The mesh's separate pieces that look like leaves: small, open (not a closed solid) and facing all ways. Null if
    /// they are not most of the mesh. <paramref name="solid"/> gets the triangles of everything else.
    /// </summary>
    private static List<Card>? FindCards(Vertex[] vertices, uint[] indices, out List<uint> solid, out float size)
    {
        solid = new List<uint>();

        // Vertices at one place are one point, whatever their normals and UVs: a flat shaded rock is one piece
        var points = new Dictionary<Vector3, int>();
        var point = new int[vertices.Length];
        var bounds = Aabb.Empty;
        for (int i = 0; i < vertices.Length; i++)
        {
            if (!points.TryGetValue(vertices[i].Position, out point[i])) points[vertices[i].Position] = point[i] = points.Count;
            bounds = bounds.Encapsulate(vertices[i].Position);
        }
        size = (bounds.Max - bounds.Min).Length;

        var parent = Enumerable.Range(0, points.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
        for (int t = 0; t < indices.Length; t += 3)
        {
            parent[Find(point[indices[t + 1]])] = Find(point[indices[t]]);
            parent[Find(point[indices[t + 2]])] = Find(point[indices[t]]);
        }

        var pieces = new Dictionary<int, Card>();
        for (int t = 0; t < indices.Length; t += 3)
        {
            int root = Find(point[indices[t]]);
            if (!pieces.TryGetValue(root, out var piece)) pieces[root] = piece = new Card();
            piece.Triangles.Add(t);
        }
        if (pieces.Count < MinCards) return null;

        var cards = new List<Card>();
        var edges = new Dictionary<(int, int), int>();
        var faces = new HashSet<(int, int, int)>();
        // Sum of n*n' over the cards: it tells whether they all face one way (tiles, a fence) or many (leaves)
        float xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
        Span<int> p = stackalloc int[3];   // outside the loops: stack space is only given back when the method returns
        foreach (var piece in pieces.Values)
        {
            bool card = piece.Triangles.Count <= MaxCardTriangles;
            var box = Aabb.Empty;
            var normal = Vector3.Zero;
            edges.Clear();
            faces.Clear();
            if (card)
                foreach (int t in piece.Triangles)
                {
                    Vector3 a = vertices[indices[t]].Position, b = vertices[indices[t + 1]].Position, c = vertices[indices[t + 2]].Position;
                    box = box.Encapsulate(a).Encapsulate(b).Encapsulate(c);
                    var cross = Vector3.Cross(b - a, c - a);
                    piece.Area += cross.Length * 0.5f;
                    if (cross.LengthSquared > normal.LengthSquared) normal = cross;

                    // A back face (the same three points again) does not close a leaf
                    (p[0], p[1], p[2]) = (point[indices[t]], point[indices[t + 1]], point[indices[t + 2]]);
                    p.Sort();
                    if (!faces.Add((p[0], p[1], p[2]))) continue;
                    foreach (var edge in new[] { (p[0], p[1]), (p[1], p[2]), (p[0], p[2]) })
                        edges[edge] = edges.GetValueOrDefault(edge) + 1;
                }
            card = card && piece.Area > 0f && (box.Max - box.Min).Length <= size * MaxCardSize && edges.ContainsValue(1);
            if (!card)
            {
                foreach (int t in piece.Triangles) solid.AddRange(new[] { indices[t], indices[t + 1], indices[t + 2] });
                continue;
            }

            piece.Center = box.Center;
            cards.Add(piece);
            if (normal.LengthSquared > 0f)
            {
                normal.Normalize();
                xx += normal.X * normal.X; yy += normal.Y * normal.Y; zz += normal.Z * normal.Z;
                xy += normal.X * normal.Y; xz += normal.X * normal.Z; yz += normal.Y * normal.Z;
            }
        }

        if (cards.Count < MinCards || solid.Count > indices.Length / 2) return null;
        float sum = xx + yy + zz;
        float alignment = (xx * xx + yy * yy + zz * zz + 2f * (xy * xy + xz * xz + yz * yz)) / (sum * sum);
        return alignment > 0.9f ? null : cards;   // 1 = all parallel, 1/3 = every direction
    }

    private static uint Morton(Vector3 p)
    {
        static uint Spread(uint v)
        {
            v = (v | (v << 16)) & 0x030000FF;
            v = (v | (v << 8)) & 0x0300F00F;
            v = (v | (v << 4)) & 0x030C30C3;
            return (v | (v << 2)) & 0x09249249;
        }
        return Spread((uint)p.X) | (Spread((uint)p.Y) << 1) | (Spread((uint)p.Z) << 2);
    }

    private static uint ReverseBits(uint v)
    {
        uint r = 0;
        for (int i = 0; i < 32; i++) r |= ((v >> i) & 1u) << (31 - i);
        return r;
    }
}
