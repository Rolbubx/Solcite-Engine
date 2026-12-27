using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace SolciteEngine.Utils;

/// <summary>
/// The files of one run of a game, in one folder: <c>log-*.log</c> (everything printed to the console),
/// <c>running-&lt;pid&gt;.marker</c> (there while the game runs) and <c>crash-*.txt</c> (the reports).
/// A marker whose process is gone means that run ended without closing, as a crash in a driver or a native library
/// does: the next run writes its report.
/// </summary>
internal sealed class CrashSession
{
    private const int KeptLogs = 10, KeptReports = 20, TailLines = 200;
    private const long MaxLogBytes = 5 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly string _game, _marker;
    private readonly Queue<string> _tail = new();
    private readonly StringBuilder _line = new();
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private StreamWriter? _log;
    private long _written;

    /// <summary>One more line for the report (the scene being played, say).</summary>
    public Func<string>? Describe { get; set; }

    public string Folder { get; }
    public string LogFile { get; }

    /// <summary>The reports written now for earlier runs that ended without closing.</summary>
    public IReadOnlyList<string> Recovered { get; }

    public CrashSession(string folder, string game)
    {
        Folder = folder;
        _game = game;
        Directory.CreateDirectory(folder);
        Recovered = RecoverEarlierRuns();
        Prune("log-*.log", KeptLogs - 1);
        Prune("crash-*.txt", KeptReports);

        int pid = Environment.ProcessId;
        LogFile = Path.Combine(folder, $"log-{Stamp()}-{pid}.log");
        _log = new StreamWriter(new FileStream(LogFile, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        _marker = Path.Combine(folder, $"running-{pid}.marker");
        File.WriteAllText(_marker, Path.GetFileName(LogFile));
    }

    /// <summary>A writer that sends what it is given to <paramref name="console"/> and to the log.</summary>
    public TextWriter Tee(TextWriter console) => TextWriter.Synchronized(new TeeWriter(console, this));

    /// <summary>Writes the report of an exception and returns its path.</summary>
    public string WriteReport(Exception? error)
    {
        var text = Header("The game stopped on an error.");
        if (Describe != null)
        {
            try { text.AppendLine(Describe()); }
            catch (Exception) { /* the game is broken: the report matters more */ }
        }
        text.AppendLine($"Running for: {_uptime.Elapsed:hh\\:mm\\:ss}");
        text.AppendLine().AppendLine("---- Error ----").AppendLine(error?.ToString() ?? "Unknown error.");
        lock (_gate)
        {
            if (_line.Length > 0) Keep();
            AppendLog(text, _tail);
        }
        return Save(text);
    }

    /// <summary>The game ended on purpose, or its report is written: the next run has nothing to recover.</summary>
    public void Close()
    {
        try { File.Delete(_marker); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* reported once more next time */ }
    }

    /// <summary>Closes the log too (tests).</summary>
    public void Dispose()
    {
        Close();
        lock (_gate)
        {
            _log?.Dispose();
            _log = null;
        }
    }

    private List<string> RecoverEarlierRuns()
    {
        var reports = new List<string>();
        foreach (var marker in Directory.GetFiles(Folder, "running-*.marker"))
        {
            try
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(marker)["running-".Length..], out int pid) || IsRunning(pid)) continue;
                string log = Path.Combine(Folder, Path.GetFileName(File.ReadAllText(marker).Trim()));
                var text = Header("The previous run ended without closing: a crash outside the game's code (graphics driver, native library), or it was killed.");
                if (File.Exists(log)) AppendLog(text, File.ReadLines(log).TakeLast(TailLines));
                reports.Add(Save(text));
                File.Delete(marker);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // another instance of the game is at it
            }
        }
        return reports;
    }

    private static bool IsRunning(int pid)
    {
        if (pid == Environment.ProcessId) return false;   // the number of an earlier run, given again
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    private StringBuilder Header(string what) => new StringBuilder()
        .AppendLine("Solcite Crash Report")
        .AppendLine(what)
        .AppendLine()
        .AppendLine($"Game: {_game}")
        .AppendLine($"Date: {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}")
        .AppendLine($"Engine: SolciteEngine {Updater.CurrentVersion}")
        .AppendLine($"System: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}), {RuntimeInformation.FrameworkDescription}");

    private static void AppendLog(StringBuilder text, IEnumerable<string> lines)
    {
        text.AppendLine().AppendLine("---- Last lines of the log ----");
        foreach (var line in lines) text.AppendLine(line);
    }

    private string Save(StringBuilder text)
    {
        string name = $"crash-{Stamp()}", file = Path.Combine(Folder, name + ".txt");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(Folder, $"{name}-{i}.txt");
        File.WriteAllText(file, text.ToString());
        return file;
    }

    private static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);

    /// <summary>Keeps the newest <paramref name="count"/> files (their names start with their date).</summary>
    private void Prune(string pattern, int count)
    {
        foreach (var file in Directory.GetFiles(Folder, pattern).OrderByDescending(f => f, StringComparer.Ordinal).Skip(count))
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* open: next time */ }
        }
    }

    private void Record(char c)
    {
        lock (_gate)
        {
            if (c == '\n') Keep();
            else if (c != '\r' && _line.Length < 4000) _line.Append(c);
        }
    }

    /// <summary>A line is complete. A game that prints every frame stops filling the file, not the report's last lines.</summary>
    private void Keep()
    {
        string line = _line.ToString();
        _line.Clear();
        _tail.Enqueue(line);
        if (_tail.Count > TailLines) _tail.Dequeue();
        if (_log == null || _written > MaxLogBytes) return;
        try
        {
            _log.WriteLine(line);
            _written += line.Length + 1;
            if (_written > MaxLogBytes) _log.WriteLine("(the log is full)");
        }
        catch (IOException) { _log = null; }   // disk full
    }

    private sealed class TeeWriter : TextWriter
    {
        private readonly TextWriter _console;
        private readonly CrashSession _session;

        public TeeWriter(TextWriter console, CrashSession session) => (_console, _session) = (console, session);

        public override Encoding Encoding => _console.Encoding;

        public override void Write(char value)
        {
            _console.Write(value);
            _session.Record(value);
        }

        public override void Flush() => _console.Flush();
    }
}
