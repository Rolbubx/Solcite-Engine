using OpenTK.Mathematics;
using SolciteEngine.Core;

namespace SolciteEngine.Scripting;

/// <summary>
/// Turns its object into a place with its own acoustics: while the camera is inside the object's box, the sounds of the
/// world echo like a room, a hall, a cave or a forest, or are muffled as under water. Music and interface sounds do not
/// change. The box itself is not drawn: move, rotate and scale the object to fit it to the place. Where zones overlap,
/// the smallest one wins.
/// </summary>
/// <example>
/// <code>
/// var cave = new GameObject(Utils.Primitives.Cube(1f), new Vector3(0f, 2f, 0f)) { Name = "Cave" };
/// cave.Scale = new Vector3(12f, 5f, 20f);
/// scene.Add(cave);
/// SoundZone.Make(cave).Place = SoundEnvironment.Cave;
/// </code>
/// </example>
public class SoundZone : Script
{
    /// <summary>What the place sounds like.</summary>
    public SoundEnvironment Place = SoundEnvironment.Room;

    /// <summary>How much of it (0 = none, 1 = all).</summary>
    public float Amount = 1f;

    /// <summary>Over how many metres inside the walls the effect comes in.</summary>
    public float Fade = 1f;

    /// <summary>Makes an object an invisible, non-solid sound zone.</summary>
    public static SoundZone Make(GameObject obj)
    {
        obj.Visible = false;
        obj.Collision = CollisionMode.None;
        return obj.GetScript<SoundZone>() ?? obj.AddScript(new SoundZone());
    }

    /// <summary>How much of the zone is heard at a point: 0 outside, up to <see cref="Amount"/> inside.</summary>
    public float At(Vector3 point)
    {
        var model = Self.Transform.WorldMatrix;
        if (MathF.Abs(model.Determinant) < 1e-9f) return 0f;
        var local = Vector3.TransformPosition(point, Matrix4.Invert(model));
        var scale = model.ExtractScale();
        float depth = MathF.Min(MathF.Min((0.5f - MathF.Abs(local.X)) * scale.X, (0.5f - MathF.Abs(local.Y)) * scale.Y),
            (0.5f - MathF.Abs(local.Z)) * scale.Z);
        if (depth <= 0f) return 0f;
        return Math.Clamp(Amount, 0f, 1f) * (Fade <= 0f ? 1f : Math.Clamp(depth / Fade, 0f, 1f));
    }

    /// <summary>Tells the mixer which zone the listener is in.</summary>
    internal static void Apply(List<GameObject> objects, Vector3 listener)
    {
        var kind = SoundEnvironment.None;
        float amount = 0f, smallest = float.MaxValue;
        foreach (var obj in objects)
        {
            if (obj.GetScript<SoundZone>() is not { Enabled: true } zone) continue;
            float here = zone.At(listener);
            if (here <= 0f) continue;
            var scale = obj.Transform.WorldMatrix.ExtractScale();
            float volume = scale.X * scale.Y * scale.Z;
            if (volume >= smallest) continue;
            smallest = volume;
            kind = zone.Place;
            amount = here;
        }
        AudioEngine.SetEnvironment(kind, amount);
    }
}
