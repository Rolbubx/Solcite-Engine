using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>
/// Turns its object into a decal: an image projected onto whatever lies inside the object's box (the ground, walls,
/// models, the terrain), lit like the surface it lands on. The box itself is not drawn. The image is projected from the
/// top of the box downwards (local −Y): its width runs along local X and its height along local −Z, so scale X and Z to
/// size it and scale Y to set how deep it reaches. Rotate the object to put it on a wall. Objects with
/// <see cref="GameObject.ReceiveDecals"/> unticked are left alone. At most 64 decals show at once (the closest).
/// </summary>
/// <example>
/// <code>
/// // A bullet hole where a ray hit, facing out of the surface, gone after 20 seconds:
/// if (Scene.PhysicsRaycast(origin, direction, 100f, out var hit))
///     Decal.Spawn(Scene, "Assets/Textures/bullet_hole.png", hit.Point, hit.Normal, size: 0.15f).Lifetime = 20f;
/// </code>
/// </example>
public class Decal : Script
{
    /// <summary>The image (png / jpg), e.g. <c>Assets/Textures/graffiti.png</c>. Its alpha cuts the shape out. Empty: a plain rectangle of <see cref="Color"/>.</summary>
    public string Texture = "";

    /// <summary>An optional normal map (e.g. <c>Assets/Textures/crack_normal.png</c>) that gives the decal relief: cracks, dents, footprints.</summary>
    public string NormalMap = "";

    /// <summary>Tints the image.</summary>
    public Color4 Color = Color4.White;

    /// <summary>How much the decal's colour covers the surface (0 = none: only the relief and material show).</summary>
    public float Opacity = 1f;

    /// <summary>How strongly the normal map bends the light (0 = flat).</summary>
    public float NormalStrength = 1f;

    /// <summary>The roughness the decal gives the surface under it (0 = glossy like fresh blood or paint, 1 = matte).</summary>
    public float Roughness = 0.7f;

    /// <summary>The metalness the decal gives the surface under it (0 = paint, dirt; 1 = bare metal).</summary>
    public float Metallic = 0f;

    /// <summary>How much <see cref="Roughness"/> and <see cref="Metallic"/> replace the surface's own (0 = keep the surface's).</summary>
    public float MaterialStrength = 1f;

    /// <summary>Makes the decal shine by itself (neon signs, glowing runes): 0 = off.</summary>
    public float Glow = 0f;

    /// <summary>Surfaces turned further than this many degrees from the projection fade out (90 = up to side-on surfaces).</summary>
    public float AngleLimit = 70f;

    /// <summary>Where decals overlap, a higher order is drawn on top.</summary>
    public int Order = 0;

    /// <summary>Seconds the decal lasts in a running game before it fades away and is deleted (0 = for ever).</summary>
    public float Lifetime = 0f;

    /// <summary>Seconds the fade at the end of <see cref="Lifetime"/> takes.</summary>
    public float FadeOut = 1f;

    private float _age;

    /// <summary>0..1: how far through the fade at the end of its lifetime the decal is (1 = fully there).</summary>
    public float Fade
    {
        get
        {
            if (Lifetime <= 0f) return 1f;
            float left = Lifetime - _age;
            return FadeOut > 0f ? Math.Clamp(left / FadeOut, 0f, 1f) : left > 0f ? 1f : 0f;
        }
    }

    public override void OnUpdate(float deltaTime)
    {
        if (Lifetime <= 0f) return;
        _age += deltaTime;
        if (_age >= Lifetime) Self.Destroy();
    }

    /// <summary>
    /// Adds a decal to <paramref name="scene"/> at <paramref name="point"/>, projected onto the surface whose normal is
    /// <paramref name="normal"/> (as a raycast reports it). <paramref name="size"/> is its width and height in metres,
    /// <paramref name="depth"/> how far it reaches into and out of the surface, <paramref name="spin"/> a turn (degrees)
    /// around the normal: give bullet holes a random one so they do not all look alike.
    /// </summary>
    public static Decal Spawn(Scene scene, string texture, Vector3 point, Vector3 normal, float size = 0.5f,
        float depth = 0.25f, float spin = 0f)
    {
        var obj = new GameObject(Utils.Primitives.Cube(1f), point)
        {
            Name = "Decal",
            Collision = CollisionMode.None,
            CastShadow = false,
        };
        obj.Transform.Rotation = Orientation(normal, spin);
        obj.Transform.Scale = new Vector3(size, depth, size);
        var decal = new Decal { Texture = texture };
        obj.AddScript(decal);
        scene.Add(obj);
        return decal;
    }

    /// <summary>The rotation that points a decal's local +Y along <paramref name="normal"/>, turned by <paramref name="spin"/> degrees around it.</summary>
    public static Quaternion Orientation(Vector3 normal, float spin = 0f)
    {
        var n = normal.LengthSquared > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
        float d = Vector3.Dot(Vector3.UnitY, n);
        Quaternion q;
        if (d > 0.99999f) q = Quaternion.Identity;
        else if (d < -0.99999f) q = Quaternion.FromAxisAngle(Vector3.UnitX, MathF.PI);   // facing straight down
        else q = Quaternion.FromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n)), MathF.Acos(d));
        if (spin != 0f) q = Quaternion.FromAxisAngle(n, spin * MathF.PI / 180f) * q;
        return q;
    }
}
