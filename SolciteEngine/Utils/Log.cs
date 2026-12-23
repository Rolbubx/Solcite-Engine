namespace SolciteEngine.Utils;

/// <summary>One line of the log, as kept in <see cref="Log.Recent"/>.</summary>
/// <param name="Id">Increases by one per line since start-up: ask for the lines after the last one you saw.</param>
public readonly record struct LogEntry(long Id, DateTime Time, string Level, string Message);

/// <summary>Minimal thread-safe console logger. Also keeps the last <see cref="HistorySize"/> lines (see <see cref="Recent"/>).</summary>
public static class Log
{
    private static readonly object Gate = new();

    /// <summary>How many recent lines are kept in memory (the MCP <c>get_logs</c> tool reads them).</summary>
    public const int HistorySize = 1000;

    private static readonly LogEntry[] History = new LogEntry[HistorySize];
    private static long _count;

    public static void Debug(string message) => Write("DEBUG", message, ConsoleColor.DarkGray);
    public static void Info(string message) => Write("INFO", message, ConsoleColor.Gray);
    public static void Warn(string message) => Write("WARN", message, ConsoleColor.Yellow);
    public static void Error(string message) => Write("ERROR", message, ConsoleColor.Red);

    /// <summary>The Id of the most recent line (0 before any).</summary>
    public static long LastId
    {
        get { lock (Gate) return _count; }
    }

    /// <summary>Severity of a level name, 0 (DEBUG) to 3 (ERROR); -1 if unknown.</summary>
    public static int Severity(string level) => level.Trim().ToUpperInvariant() switch
    {
        "DEBUG" => 0,
        "INFO" => 1,
        "WARN" or "WARNING" => 2,
        "ERROR" => 3,
        _ => -1,
    };

    /// <summary>
    /// The most recent lines still in memory, oldest first: at most <paramref name="max"/>, only those after
    /// <paramref name="afterId"/>, at least as severe as <paramref name="minSeverity"/> and containing
    /// <paramref name="contains"/> (case-insensitive) when given.
    /// </summary>
    public static List<LogEntry> Recent(int max, long afterId = 0, int minSeverity = 0, string? contains = null)
    {
        var found = new List<LogEntry>();
        lock (Gate)
        {
            long first = Math.Max(Math.Max(1, afterId + 1), _count - HistorySize + 1);
            for (long id = _count; id >= first && found.Count < max; id--)   // newest first, so the limit keeps the latest
            {
                var entry = History[(id - 1) % HistorySize];
                if (Severity(entry.Level) < minSeverity) continue;
                if (contains != null && !entry.Message.Contains(contains, StringComparison.OrdinalIgnoreCase)) continue;
                found.Add(entry);
            }
        }
        found.Reverse();
        return found;
    }

    private static void Write(string level, string message, ConsoleColor color)
    {
        lock (Gate)
        {
            var now = DateTime.Now;
            _count++;
            History[(_count - 1) % HistorySize] = new LogEntry(_count, now, level, message);

            var previous = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine($"[{now:HH:mm:ss.fff}] [{level,-5}] {message}");
            Console.ForegroundColor = previous;
        }
    }
}
