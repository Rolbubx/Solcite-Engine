using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// The wind of a scene (<c>scene.Wind</c>): it sways foliage (<see cref="GameObject.Foliage"/>) and, unless a grass layer
/// says otherwise, the grass.
/// </summary>
public sealed class Wind
{
    /// <summary>Where it blows on the ground plane (x, z). Only the direction counts.</summary>
    public Vector2 Direction { get; set; } = new(1f, 0.3f);

    /// <summary>How far it bends things (0 = still air, 1 = a gale).</summary>
    public float Strength { get; set; } = 0.35f;

    /// <summary>How fast the gusts travel.</summary>
    public float Speed { get; set; } = 1.6f;

    /// <summary>Foliage nearer than this (metres from the camera) moves in full: every frame, with its leaves fluttering.
    /// Farther, it moves more cheaply: a few times a second, no flutter.</summary>
    public float DetailDistance { get; set; } = 30f;

    /// <summary>Beyond this distance foliage stands still (it settles gradually before it). 0: nothing moves.</summary>
    public float MaxDistance { get; set; } = 80f;

    /// <summary><see cref="Direction"/> with a length of 1 (+X if it is zero).</summary>
    internal Vector2 Heading => Direction.LengthSquared > 1e-6f ? Direction.Normalized() : Vector2.UnitX;
}
