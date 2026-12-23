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
