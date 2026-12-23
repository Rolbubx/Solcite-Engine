using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// Makes the bones of an object's model sway in <c>scene.Wind</c> like a tree or a plant: the base holds, branches lag
/// and bend further out, the tips flutter. No animation clip is needed, and an <see cref="Scripting.Animator"/> can play
/// underneath. Turn it on with <c>tree.Foliage = new FoliageSway();</c> or the Foliage box in the Inspector.
/// </summary>
public sealed class FoliageSway
{
    private const float MaxBend = 0.6f;    // radians over a whole branch at wind strength 1
    private const float MaxTurn = 0.5f;    // no single bone turns further than this

    /// <summary>How much it gives in the wind: 0 rigid, 1 a normal tree, 2 a sapling.</summary>
    public float Flexibility { get; set; } = 1f;

    /// <summary>The small fast shiver of the tips (leaves): 0 none.</summary>
    public float Flutter { get; set; } = 1f;

    internal FoliageSway Clone() => new() { Flexibility = Flexibility, Flutter = Flutter };

    /// <summary>How often foliage past <see cref="Wind.DetailDistance"/> is posed, per second.</summary>
    internal const float FarRate = 15f;

    /// <summary>Poses <paramref name="pose"/> for the wind at <paramref name="time"/> seconds.</summary>
    /// <param name="rig">The model's bones.</param>
    /// <param name="pose">The pose of the object.</param>
    /// <param name="wind">The scene's wind.</param>
    /// <param name="time">Seconds of weather.</param>
    /// <param name="world">The object's world matrix: the wind comes from the same side however it is turned.</param>
    /// <param name="fade">1 moves fully, 0 stands still (distance).</param>
    /// <param name="detail">How much of the leaf flutter is left (distance).</param>
    internal void Apply(FoliageRig rig, SkeletonPose pose, Wind wind, float time, Matrix4 world, float fade = 1f, float detail = 1f)
    {
        float strength = MathF.Max(wind.Strength, 0f) * fade;
        float flutter = Flutter * detail;
        if (strength <= 0f || rig.Joints.Length == 0) { pose.ClearSway(); return; }

        var heading = wind.Heading;
        var local = Vector3.TransformVector(new Vector3(heading.X, 0f, heading.Y), Matrix4.Invert(world));
        local.Y = 0f;
        local = local.LengthSquared > 1e-12f ? local.Normalized() : Vector3.UnitX;
        var lean = Vector3.Cross(Vector3.UnitY, local);   // turning "up" about this axis tips it downwind

        var origin = world.ExtractTranslation();
        float travel = (origin.X * heading.X + origin.Z * heading.Y) * 0.35f;   // gusts cross the field, as over the grass
        float seed = origin.X * 1.37f + origin.Z * 2.11f;
        float speed = wind.Speed;
        float amount = MaxBend * strength * MathF.Max(Flexibility, 0f);

        foreach (var joint in rig.Joints)
        {
            float delay = joint.Along * 1.2f;
            float phase = joint.Phase + seed;
            float gust = MathF.Sin(travel - time * speed + delay * 0.3f) * 0.5f + 0.5f;
            float bend = 0.35f + 0.65f * gust + 0.3f * MathF.Sin(time * speed * 1.7f + phase - delay);
            float swing = joint.Horizontal * 0.6f * MathF.Sin(time * speed * 1.3f + phase * 1.7f - delay);

            var turn = Turn(lean, amount * joint.Weight * bend) * Turn(Vector3.UnitY, amount * joint.Weight * swing);
            if (joint.Tip && flutter > 0f)
            {
                var axis = Vector3.Cross(joint.Direction, lean);
                axis = axis.LengthSquared > 1e-6f ? axis.Normalized() : local;
                turn *= Turn(axis, 0.06f * strength * flutter * MathF.Sin(time * speed * 7f + phase * 3f));
            }
            pose.SetSway(joint.Node, turn);
        }
    }

    private static Matrix4 Turn(Vector3 axis, float angle) => Matrix4.CreateFromAxisAngle(axis, Math.Clamp(angle, -MaxTurn, MaxTurn));
}
