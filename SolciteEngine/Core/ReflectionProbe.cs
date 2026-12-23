using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// A point that photographs the scene in all six directions (a cubemap, blurred into a chain of roughness levels). Objects
/// inside its <see cref="Radius"/> reflect that picture instead of just the sky: a polished metal near a wall shows the
/// wall, the crates, the sun. Place one in each room or open area where shiny surfaces matter.
/// </summary>
public sealed class ReflectionProbe : Light, IDisposable
{
    public ReflectionProbe(Vector3 position)
    {
        Name = "Reflection Probe";
        Position = position;
        Color = new Color4(0.4f, 0.8f, 1f, 1f);   // only the colour of its marker in the editor
    }

    /// <summary>Where the picture is taken from (put it in the middle of the space, about head height).</summary>
    public Vector3 Position { get; set; }

    /// <summary>Objects up to this far away use the probe; it fades out towards the edge.</summary>
    public float Radius { get; set; } = 15f;

    /// <summary>
    /// Makes the reflections stick to the room instead of floating at infinity: the picture is treated as taken inside a
    /// box of <see cref="BoxSize"/> around the probe (right for rooms, corridors and yards; off for open land).
    /// </summary>
    public bool BoxProjection { get; set; } = true;

    /// <summary>Size of that box; zero on an axis = twice <see cref="Radius"/>.</summary>
    public Vector3 BoxSize { get; set; }

    /// <summary>Pixels per side of the cubemap (64 .. 512); 128 is enough for all but mirror-like surfaces.</summary>
    public int Resolution { get; set; } = 128;

    /// <summary>
    /// False: taken once (when the scene starts, or when you call <see cref="Recapture"/> / press Capture in the editor).
    /// True: taken again every <see cref="Interval"/> seconds, so moving objects and the time of day show up (costs 6 scene renders each time).
    /// </summary>
    public bool Realtime { get; set; }

    public float Interval { get; set; } = 2f;

    /// <summary>
    /// How much of the surrounding light the probe also gives to the diffuse lighting (0 = reflections only; 1 = objects
    /// near a coloured wall pick up its colour, replacing the sky's ambient light).
    /// </summary>
    public float DiffuseInfluence { get; set; }

    /// <summary>Asks for a new picture on the next frame.</summary>
    public void Recapture() => Dirty = true;

    internal bool Dirty { get; set; } = true;
    internal ProbeMaps? Maps { get; set; }
    internal Vector3 CapturedAt { get; set; } = new(float.NaN);
    internal long CapturedTick { get; set; }

    /// <summary>A probe does not follow objects.</summary>
    internal override void FollowObject() => Follow = null;

    /// <summary>The box the picture is projected on.</summary>
    public void GetBox(out Vector3 min, out Vector3 max)
    {
        var size = new Vector3(BoxSize.X > 0f ? BoxSize.X : Radius * 2f, BoxSize.Y > 0f ? BoxSize.Y : Radius * 2f,
            BoxSize.Z > 0f ? BoxSize.Z : Radius * 2f);
        min = Position - size * 0.5f;
        max = Position + size * 0.5f;
    }

    public void Dispose()
    {
        Maps?.Dispose();
        Maps = null;
    }
}
