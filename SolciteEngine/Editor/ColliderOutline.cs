using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SolciteEngine.Core;
using SolciteEngine.Scripting;

namespace SolciteEngine.Editor;

/// <summary>
/// Lines that show the collider of the selected object: a box, a sphere (three circles) or a capsule (two spheres and four
/// lines). Green for a <see cref="Rigidbody"/> (it moves), pale blue for the static world. A Mesh collider shows its bounding box.
/// </summary>
public sealed class ColliderOutline
{
    private const int Segments = 32;
    private const int Circles = 6;
    private const int BoxVertices = 8;
    private const int LineVertices = 8;

    private readonly Mesh _mesh;

    public ColliderOutline(Scene scene)
    {
        int count = BoxVertices + Circles * Segments + LineVertices;
        var vertices = new Vertex[count];
        for (int i = 0; i < count; i++) vertices[i] = new Vertex(Vector3.Zero, Vector3.UnitY, Vector2.Zero);

        var indices = new List<uint>();
        foreach (var (a, b) in new[] { (0, 1), (1, 2), (2, 3), (3, 0), (4, 5), (5, 6), (6, 7), (7, 4), (0, 4), (1, 5), (2, 6), (3, 7) })
        {
            indices.Add((uint)a);
            indices.Add((uint)b);
        }
        for (int c = 0; c < Circles; c++)
            for (int i = 0; i < Segments; i++)
            {
                indices.Add((uint)(BoxVertices + c * Segments + i));
                indices.Add((uint)(BoxVertices + c * Segments + (i + 1) % Segments));
            }
        for (int l = 0; l < LineVertices; l += 2)
        {
            indices.Add((uint)(BoxVertices + Circles * Segments + l));
            indices.Add((uint)(BoxVertices + Circles * Segments + l + 1));
        }

        _mesh = new Mesh(vertices, indices.ToArray(), PrimitiveType.Lines);
        Object = new GameObject(_mesh, Vector3.Zero)
        {
            Name = "Collider outline",
            Unlit = true,
            CastShadow = false,
            ReceiveShadow = false,
            Collision = CollisionMode.None,
            EditorOnly = true,
            Overlay = true,
            Visible = false,
        };
        scene.Add(Object);
    }

    public GameObject Object { get; }

    public void Hide() => Object.Visible = false;

    /// <summary>Outlines a box in the world (an irradiance volume).</summary>
    public void ShowBox(Vector3 min, Vector3 max, Color4 color)
    {
        var v = _mesh.Vertices;
        for (int i = 0; i < v.Length; i++) v[i].Position = min;
        // Corners in the order the box's edges expect: around the bottom (0-3), then around the top (4-7)
        for (int i = 0; i < 8; i++)
            v[i].Position = new Vector3(((i + 1) & 2) == 0 ? min.X : max.X, i < 4 ? min.Y : max.Y, (i & 2) == 0 ? min.Z : max.Z);
        Object.Color = color;
        _mesh.UpdateVertices();
        Object.Visible = true;
    }

    /// <summary>Outlines <paramref name="target"/>'s collider, or hides the outline if it has none.</summary>
    public void Show(GameObject? target)
    {
        if (target == null || target.EditorOnly || target.Collision == CollisionMode.None || target.Model.Parts.Count == 0)
        {
            Object.Visible = false;
            return;
        }

        var bounds = target.Collision == CollisionMode.Mesh && target.Pose is { } pose ? pose.Solid.Bounds : target.Model.Bounds;
        var world = target.Transform.WorldMatrix;
        var rotation = target.Transform.WorldRotation;
        var scale = world.ExtractScale();
        scale = new Vector3(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z));
        var center = Vector3.TransformPosition(bounds.Center, world);
        var extents = bounds.Extents * scale;

        var v = _mesh.Vertices;
        // Everything not used stays on one point, which draws nothing.
        for (int i = 0; i < v.Length; i++) v[i].Position = center;

        var x = Vector3.Transform(Vector3.UnitX, rotation);
        var y = Vector3.Transform(Vector3.UnitY, rotation);
        var z = Vector3.Transform(Vector3.UnitZ, rotation);

        switch (target.Collision)
        {
            case CollisionMode.Sphere:
            {
                float r = MathF.Max(extents.X, MathF.Max(extents.Y, extents.Z));
                Circle(0, center, x, y, r);
                Circle(1, center, y, z, r);
                Circle(2, center, x, z, r);
                break;
            }
            case CollisionMode.Capsule:
            {
                float r = MathF.Max(extents.X, extents.Z);
                float half = MathF.Max(0f, extents.Y - r);
                var top = center + y * half;
                var bottom = center - y * half;
                Circle(0, top, x, y, r);
                Circle(1, top, y, z, r);
                Circle(2, top, x, z, r);
                Circle(3, bottom, x, y, r);
                Circle(4, bottom, y, z, r);
                Circle(5, bottom, x, z, r);
                int line = BoxVertices + Circles * Segments;
                var sides = new[] { x * r, -x * r, z * r, -z * r };
                for (int s = 0; s < 4; s++)
                {
                    v[line + s * 2].Position = top + sides[s];
                    v[line + s * 2 + 1].Position = bottom + sides[s];
                }
                break;
            }
            default:
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? bounds.Min.X : bounds.Max.X, (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y, (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
                    v[i].Position = Vector3.TransformPosition(corner, world);
                }
                break;
        }

        bool moves = target.Scripts.Any(s => s is Rigidbody);
        Object.Color = moves ? new Color4(0.25f, 1f, 0.45f, 1f) : new Color4(0.45f, 0.75f, 1f, 1f);
        _mesh.UpdateVertices();
        Object.Visible = true;
    }

    private void Circle(int index, Vector3 center, Vector3 u, Vector3 w, float radius)
    {
        var v = _mesh.Vertices;
        int first = BoxVertices + index * Segments;
        for (int i = 0; i < Segments; i++)
        {
            float a = MathF.Tau * i / Segments;
            v[first + i].Position = center + (u * MathF.Cos(a) + w * MathF.Sin(a)) * radius;
        }
    }
}
