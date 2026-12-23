namespace SolciteEngine.Scripting;

/// <summary>
/// Turns its object into a puddle: where the object touches flat enough ground, that ground gets wet, dark and
/// mirror-like, following every bump. The object itself is not drawn. Move it to move the puddle, scale X and Z to
/// resize it (the disc's radius is 1 m), and rotate it around Y to turn a stretched one. It reflects the sky, and the
/// objects that have <see cref="Core.GameObject.CastReflection"/> ticked. At most 16 puddles show at once (the closest).
/// </summary>
public class Puddle : Script
{
    /// <summary>How much the water mirrors the objects that cast reflections (0 = none, 1 = a mirror).</summary>
    public float Reflection = 0.8f;

    /// <summary>How far above or below the object the ground may be and still get wet, in metres.</summary>
    public float Reach = 0.15f;

    /// <summary>How ragged the shore is: 0 = a clean ellipse, 1 = very irregular.</summary>
    public float Irregularity = 0.5f;
}
