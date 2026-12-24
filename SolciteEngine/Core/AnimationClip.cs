using OpenTK.Mathematics;

namespace SolciteEngine.Core;

/// <summary>The keys of one node in a clip: position, rotation and scale over time (any of the three may be absent).</summary>
public sealed class NodeTrack
{
    public NodeTrack(int node, float[] positionTimes, Vector3[] positions, float[] rotationTimes, Quaternion[] rotations,
        float[] scaleTimes, Vector3[] scales)
    {
        Node = node;
        PositionTimes = positionTimes;
        Positions = positions;
        RotationTimes = rotationTimes;
        Rotations = rotations;
        ScaleTimes = scaleTimes;
        Scales = scales;
    }

    /// <summary>Index of the animated node in the <see cref="Skeleton"/>.</summary>
    public int Node { get; }

    public float[] PositionTimes { get; }
    public Vector3[] Positions { get; }
    public float[] RotationTimes { get; }
    public Quaternion[] Rotations { get; }
    public float[] ScaleTimes { get; }
    public Vector3[] Scales { get; }

    public bool AnimatesPosition => Positions.Length > 0;
    public bool AnimatesRotation => Rotations.Length > 0;
    public bool AnimatesScale => Scales.Length > 0;

    public Vector3 SamplePosition(float time, Vector3 fallback) => Positions.Length == 0 ? fallback : Lerp(PositionTimes, Positions, time);

    public Vector3 SampleScale(float time, Vector3 fallback) => Scales.Length == 0 ? fallback : Lerp(ScaleTimes, Scales, time);

    public Quaternion SampleRotation(float time, Quaternion fallback)
    {
        if (Rotations.Length == 0) return fallback;
        int next = Find(RotationTimes, time);
        if (next == 0) return Rotations[0];
        if (next >= Rotations.Length) return Rotations[^1];
        float span = RotationTimes[next] - RotationTimes[next - 1];
        float t = span <= 1e-9f ? 0f : (time - RotationTimes[next - 1]) / span;
        return Quaternion.Slerp(Rotations[next - 1], Rotations[next], t);
    }

    private static Vector3 Lerp(float[] times, Vector3[] values, float time)
    {
        int next = Find(times, time);
        if (next == 0) return values[0];
        if (next >= values.Length) return values[^1];
        float span = times[next] - times[next - 1];
        float t = span <= 1e-9f ? 0f : (time - times[next - 1]) / span;
        return Vector3.Lerp(values[next - 1], values[next], t);
    }

    /// <summary>Index of the first key after <paramref name="time"/> (the length of the array if there is none).</summary>
    internal static int Find(float[] times, float time)
    {
        int lo = 0, hi = times.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (times[mid] <= time) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}

/// <summary>One animation of a model (walk, run, idle...): keys for the nodes it moves. Shared by every object using the model.</summary>
public sealed class AnimationClip
{
    public AnimationClip(string name, float duration, NodeTrack[] tracks)
    {
        Name = name;
        Duration = MathF.Max(duration, 0f);
        Tracks = tracks;
    }

    public string Name { get; }

    /// <summary>Length in seconds.</summary>
    public float Duration { get; }

    public NodeTrack[] Tracks { get; }

    /// <summary>The keys of the blend shapes it moves.</summary>
    internal ShapeTrack[] Shapes { get; init; } = Array.Empty<ShapeTrack>();
}
