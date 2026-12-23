using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>
/// A box filled with a grid of irradiance probes: real-time diffuse global illumination. Each probe looks at the scene
/// around it and keeps the light arriving from every direction; surfaces in the box take their ambient light from the
/// nearest probes instead of the sky, so a room is dark inside and a red wall tints what is next to it.
/// A few probes are redone every frame, so moving lights and objects show up after a moment; once nothing has changed
/// for a while, only one probe every <see cref="IdleInterval"/> frames. Each probe also remembers how far away the walls
/// around it are, so its light does not reach surfaces on their other side. A probe that would stand in a wall moves out of
/// it, or is left out when it is shut in, so the box can be exactly the size of a room.
/// </summary>
public sealed class IrradianceVolume : Light, IDisposable
{
    /// <summary>The most probes along one side of the box.</summary>
    public const int MaxProbesPerSide = 32;

    /// <summary>The most probes in one volume (a wider spacing is used beyond that).</summary>
    public const int MaxProbes = 4096;

    public IrradianceVolume(Vector3 position)
    {
        Name = "Irradiance Volume";
        Position = position;
        Color = new Color4(1f, 0.6f, 0.2f, 1f);   // only the colour of its marker and box in the editor
    }

    /// <summary>The middle of the box.</summary>
    public Vector3 Position { get; set; }

    /// <summary>Size of the box in metres.</summary>
    public Vector3 Size { get; set; } = new(16f, 6f, 16f);

    /// <summary>Wanted distance between probes in metres (smaller = finer light, slower to refresh).</summary>
    public float Spacing { get; set; } = 2f;

    /// <summary>Probes redone each frame (each costs 6 small scene renders).</summary>
    public int ProbesPerFrame { get; set; } = 2;

    /// <summary>How much of a probe's old light is kept when it is redone (0 = none: fastest reaction, visible steps).</summary>
    public float Smoothing { get; set; } = 0.3f;

    /// <summary>With nothing changed, one probe is redone every this many frames (1 = every frame).</summary>
    public int IdleInterval { get; set; } = 4;

    /// <summary>Probes are not redone while the camera is further than this from the box, in metres (0 = always).</summary>
    public float UpdateDistance { get; set; } = 60f;

    /// <summary>Rounds over the whole grid at full speed after a change: enough for a few bounces and the smoothing.</summary>
    internal const int SettleRounds = 8;

    private int? _signature;   // the lights and objects the probes last saw
    private int _settle;       // probes still to redo at full speed
    private int _idleFrames;

    /// <summary>How many probes to redo this frame.</summary>
    /// <param name="signature">A hash of the lights and objects around the box: it changes when they do.</param>
    /// <param name="distance">From the camera to the box.</param>
    internal int TakeBudget(int signature, float distance)
    {
        if (UpdateDistance > 0f && distance > UpdateDistance) return 0;

        var counts = ProbeCounts;
        int total = counts.X * counts.Y * counts.Z;
        if (_signature != signature)
        {
            _signature = signature;
            _settle = total * SettleRounds;
        }
        if (Ready && _settle <= 0) return ++_idleFrames % Math.Max(IdleInterval, 1) == 0 ? 1 : 0;

        _idleFrames = 0;
        int budget = Math.Clamp(ProbesPerFrame, 1, Math.Min(64, total));
        _settle -= budget;
        return budget;
    }

    /// <summary>The intensity the shaders get: probe pictures see 1, or it would multiply at every bounce.</summary>
    internal float IntensityFor(bool capturing) => capturing ? 1f : Intensity;

    /// <summary>
    /// How much of a surface's ambient light at <paramref name="p"/> comes from the volume: 1 inside the box, fading to 0
    /// over one probe spacing beyond its faces. The same as in gi_probes.glsl and fx_ssgi_apply.frag.
    /// </summary>
    internal float WeightAt(Vector3 p)
    {
        GetBox(out var min, out var max);
        var counts = ProbeCounts;
        var cells = new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1);
        var outside = Vector3.ComponentMax(Vector3.ComponentMax(min - p, p - max), Vector3.Zero) * cells / (max - min);
        return 1f - Math.Clamp(MathF.Max(outside.X, MathF.Max(outside.Y, outside.Z)), 0f, 1f);
    }

    /// <summary>Forgets the light gathered so far and starts again.</summary>
    public void Recapture() => Layout = default;

    /// <summary>The box.</summary>
    public void GetBox(out Vector3 min, out Vector3 max)
    {
        var half = Vector3.ComponentMax(Size, new Vector3(0.1f)) * 0.5f;
        min = Position - half;
        max = Position + half;
    }

    /// <summary>Number of probes along each axis.</summary>
    public Vector3i ProbeCounts
    {
        get
        {
            float spacing = MathF.Max(Spacing, 0.25f);
            while (true)
            {
                int Along(float length) =>
                    Math.Clamp((int)MathF.Ceiling(MathF.Max(length, 0.1f) / spacing) + 1, 2, MaxProbesPerSide);
                var counts = new Vector3i(Along(Size.X), Along(Size.Y), Along(Size.Z));
                if (counts.X * counts.Y * counts.Z <= MaxProbes) return counts;
                spacing *= 1.1f;
            }
        }
    }

    /// <summary>The point of the grid of probe (x, y, z): the outer ones are on the faces of the box. It stands there unless a wall is in the way.</summary>
    public Vector3 ProbePosition(int x, int y, int z)
    {
        GetBox(out var min, out var max);
        var counts = ProbeCounts;
        return min + (max - min) * new Vector3(x / (counts.X - 1f), y / (counts.Y - 1f), z / (counts.Z - 1f));
    }

    /// <summary>The volume's box as the shaders take it.</summary>
    internal ProbeBox Reach
    {
        get
        {
            GetBox(out var min, out var max);
            var counts = ProbeCounts;
            return new ProbeBox((min + max) * 0.5f, (max - min) * 0.5f, (max - min) / new Vector3(counts.X - 1, counts.Y - 1, counts.Z - 1));
        }
    }

    internal IrradianceMaps? Maps { get; set; }

    /// <summary>Per probe, the shift from its point of the grid (null = not used), and the hash of what stood around it then (null = not placed yet).</summary>
    internal (int? Around, Vector3? Shift)[] Shifts { get; set; } = Array.Empty<(int?, Vector3?)>();

    /// <summary>The box and grid the gathered light belongs to; when they change it is started again.</summary>
    internal (Vector3 Position, Vector3 Size, Vector3i Counts) Layout { get; set; }

    /// <summary>The next probe to redo.</summary>
    internal int Next { get; set; }

    /// <summary>True once every probe has been done at least once: only then is the grid used.</summary>
    internal bool Ready { get; set; }

    /// <summary>A volume does not follow objects.</summary>
    internal override void FollowObject() => Follow = null;

    public void Dispose()
    {
        Maps?.Dispose();
        Maps = null;
        Layout = default;
    }
}

/// <summary>Where a grid of probes gives light: fully within <see cref="Half"/> of the centre, fading out over <see cref="Fade"/> beyond.</summary>
internal readonly record struct ProbeBox(Vector3 Center, Vector3 Half, Vector3 Fade);
