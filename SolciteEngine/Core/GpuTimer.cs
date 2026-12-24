using OpenTK.Graphics.OpenGL4;

namespace SolciteEngine.Core;

/// <summary>
/// Measures how long the GPU spends on a stretch of a frame. The answer comes a few frames later: waiting for it would
/// cost more than what is measured. Only one stretch at a time can be measured in a frame (an OpenGL limit).
/// </summary>
internal sealed class GpuTimer : IDisposable
{
    private const int InFlight = 4;
    private readonly int[] _queries = new int[InFlight];
    private readonly int[] _work = new int[InFlight];   // what was done in each, as given to End; 0 = not waiting for it
    private int _next;
    private bool _running;

    public GpuTimer() => GL.GenQueries(InFlight, _queries);

    /// <summary>Starts measuring, unless the answers of earlier frames are still all outstanding.</summary>
    public void Begin()
    {
        if (_work[_next] != 0) return;
        GL.BeginQuery(QueryTarget.TimeElapsed, _queries[_next]);
        _running = true;
    }

    /// <param name="work">How much was done since <see cref="Begin"/> (0 = nothing worth knowing).</param>
    public void End(int work)
    {
        if (!_running) return;
        _running = false;
        GL.EndQuery(QueryTarget.TimeElapsed);
        _work[_next] = work;
        if (work != 0) _next = (_next + 1) % InFlight;
    }

    /// <summary>The next answer that has arrived: milliseconds and the work done in them.</summary>
    public bool TryRead(out float milliseconds, out int work)
    {
        for (int i = 0; i < InFlight; i++)
        {
            int slot = (_next + i) % InFlight;   // oldest first
            if (_work[slot] == 0) continue;
            GL.GetQueryObject(_queries[slot], GetQueryObjectParam.QueryResultAvailable, out int ready);
            if (ready == 0) break;
            GL.GetQueryObject(_queries[slot], GetQueryObjectParam.QueryResult, out long nanoseconds);
            milliseconds = nanoseconds / 1e6f;
            work = _work[slot];
            _work[slot] = 0;
            return true;
        }
        milliseconds = 0f;
        work = 0;
        return false;
    }

    public void Dispose() => GL.DeleteQueries(InFlight, _queries);
}

/// <summary>
/// Measures the GPU time of a whole frame with timestamps, which, unlike <see cref="GpuTimer"/>, may surround other
/// measurements. The answer comes a few frames later.
/// </summary>
internal sealed class GpuFrameTimer : IDisposable
{
    private const int InFlight = 6;
    private readonly int[] _start = new int[InFlight], _end = new int[InFlight];
    private readonly int[] _tags = new int[InFlight];   // as given to Begin; 0 = not waiting
    private int _next;
    private bool _running;

    public GpuFrameTimer()
    {
        GL.GenQueries(InFlight, _start);
        GL.GenQueries(InFlight, _end);
    }

    /// <param name="tag">Anything but 0: given back with the time.</param>
    public void Begin(int tag)
    {
        _running = _tags[_next] == 0;
        if (!_running) return;
        GL.QueryCounter(_start[_next], QueryCounterTarget.Timestamp);
        _tags[_next] = tag;
    }

    public void End()
    {
        if (!_running) return;
        _running = false;
        GL.QueryCounter(_end[_next], QueryCounterTarget.Timestamp);
        _next = (_next + 1) % InFlight;
    }

    /// <summary>The next answer that has arrived: milliseconds and the tag they were measured with.</summary>
    public bool TryRead(out float milliseconds, out int tag)
    {
        for (int i = 0; i < InFlight; i++)
        {
            int slot = (_next + i) % InFlight;   // oldest first
            if (_tags[slot] == 0) continue;
            GL.GetQueryObject(_end[slot], GetQueryObjectParam.QueryResultAvailable, out int ready);
            if (ready == 0) break;
            GL.GetQueryObject(_start[slot], GetQueryObjectParam.QueryResult, out long from);
            GL.GetQueryObject(_end[slot], GetQueryObjectParam.QueryResult, out long to);
            milliseconds = (to - from) / 1e6f;
            tag = _tags[slot];
            _tags[slot] = 0;
            return true;
        }
        milliseconds = 0f;
        tag = 0;
        return false;
    }

    public void Dispose()
    {
        GL.DeleteQueries(InFlight, _start);
        GL.DeleteQueries(InFlight, _end);
    }
}

/// <summary>
/// Picks the resolution the scene is drawn at from the time the GPU takes, to hold <see cref="TargetFrameRate"/>; temporal
/// anti-aliasing then scales the picture up (see <see cref="Effects.TaaEffect"/>). The interface stays at full size. The
/// scale moves in small steps, and only on several frames' evidence, so that it does not show. No GPU involved here.
/// </summary>
public sealed class DynamicResolution
{
    /// <summary>Scales move by this much.</summary>
    private const float Step = 0.05f;

    private const int Window = 8;          // frames looked at; longer than the period of the staggered shadows
    private const int RaiseAfter = 45;     // frames at one scale before trying a finer one
    private const float Share = 0.9f;      // of the frame's time the scene may take: the interface and the swap need the rest

    private readonly float[] _times = new float[Window], _sorted = new float[Window];
    private int _count;
    private float _scale = 1f;

    public bool Enabled { get; set; }
    public float TargetFrameRate { get; set; } = 60f;

    /// <summary>The smallest scale of the width and height (0.25 .. 1).</summary>
    public float MinScale { get; set; } = 0.6f;

    /// <summary>The largest one.</summary>
    public float MaxScale { get; set; } = 1f;

    /// <summary>The scale to draw at.</summary>
    public float Scale => Math.Clamp(_scale, Least, Most);

    /// <summary>What the GPU took for the last frames (the slower ones of them), in milliseconds; 0 before any.</summary>
    public float GpuMilliseconds { get; private set; }

    /// <summary>The GPU time to stay under, in milliseconds.</summary>
    public float BudgetMilliseconds => 1000f / Math.Max(TargetFrameRate, 1f) * Share;

    private float Most => Math.Clamp(MaxScale, 0.25f, 1f);
    private float Least => Math.Clamp(MinScale, 0.25f, Most);

    /// <summary>One frame drawn at <paramref name="scale"/> took <paramref name="milliseconds"/> on the GPU.</summary>
    public void Report(float milliseconds, float scale)
    {
        // Answers come late: those of another scale say nothing about this one
        if (!(milliseconds > 0f) || MathF.Abs(scale - Scale) > 0.001f) return;
        _times[_count++ % Window] = milliseconds;
        if (_count < Window) return;

        Array.Copy(_times, _sorted, Window);
        Array.Sort(_sorted);
        float time = _sorted[Window * 3 / 4];   // one slow frame does not move it, every other one does
        GpuMilliseconds = time;

        float now = Scale, budget = BudgetMilliseconds;
        if (time > budget && now > Least)
        {
            // The time goes with the pixels, at most; aim a little under, two steps at a time at most
            float wanted = now * MathF.Sqrt(budget * 0.95f / time);
            float steps = Math.Clamp(MathF.Ceiling((now - wanted) / Step - 0.01f), 1f, 2f);
            Set(now - steps * Step);
        }
        else if (_count >= RaiseAfter && now < Most)
        {
            float finer = Math.Min(now + Step, Most);
            if (time * (finer * finer) / (now * now) < budget * 0.95f) Set(finer);
        }
    }

    /// <summary>Back to full size, with nothing known.</summary>
    public void Reset()
    {
        _scale = 1f;
        _count = 0;
        GpuMilliseconds = 0f;
    }

    private void Set(float scale)
    {
        _scale = Math.Clamp(MathF.Round(scale / Step) * Step, Least, Most);
        _count = 0;
    }
}
