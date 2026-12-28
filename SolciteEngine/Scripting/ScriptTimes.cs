using System.Diagnostics;

namespace SolciteEngine.Scripting;

/// <summary>
/// How long each kind of script takes, for the F3 debug overlay. Off (and free but for one test) until the overlay is
/// shown. Counts OnStart, OnUpdate, OnFixedUpdate and OnLateUpdate, not key or collision callbacks. Main thread only.
/// </summary>
internal static class ScriptTimes
{
    private static readonly Dictionary<Type, long> Ticks = new();

    internal static bool Enabled { get; set; }

    /// <summary>When a script call starts; 0 while nothing is measured.</summary>
    internal static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    internal static void Stop(Script script, long started)
    {
        if (started == 0) return;
        var type = script.GetType();
        Ticks[type] = Ticks.GetValueOrDefault(type) + (Stopwatch.GetTimestamp() - started);
    }

    /// <summary>The milliseconds spent in each script type (by name) since the last call.</summary>
    internal static Dictionary<string, double> Take()
    {
        var times = new Dictionary<string, double>();
        foreach (var (type, ticks) in Ticks)
            times[type.Name] = times.GetValueOrDefault(type.Name) + ticks * 1000.0 / Stopwatch.Frequency;
        Ticks.Clear();   // also lets go of types a script reload replaced
        return times;
    }
}
