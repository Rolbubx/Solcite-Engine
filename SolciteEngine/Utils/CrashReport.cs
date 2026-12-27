using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SolciteEngine.Utils;

/// <summary>
/// Solcite Crash Report, in every finished game: the log of each run, a report when the game crashes, and a window that
/// shows it to the player (<see cref="CrashReportWindow"/>). The window is the game's own program started again, since
/// the one that crashed cannot draw any more. Nothing is sent anywhere. The files are in
/// <c>%LocalAppData%/SolciteEngine/Logs/&lt;game&gt;</c> (<c>~/.local/share/SolciteEngine/Logs/&lt;game&gt;</c> on Linux).
/// </summary>
internal static class CrashReport
{
    internal const string WindowArgument = "--solcite-crash-report";

    private static CrashSession? _session;

    /// <summary>One more line for the report.</summary>
    internal static Func<string>? Describe
    {
        set { if (_session != null) _session.Describe = value; }
    }

    /// <summary>The name of the game's program: what the player knows it by.</summary>
    private static string GameName =>
        Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { Length: > 0 } exe && exe != "dotnet" ? exe
            : Assembly.GetEntryAssembly()?.GetName().Name ?? "game";

    /// <summary>Called once, before the game's window exists. Started with <see cref="WindowArgument"/>, shows the report and exits.</summary>
    internal static void Start()
    {
        var args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, WindowArgument);
        if (at >= 0 && at + 1 < args.Length)
        {
            ShowWindow(args[at + 1], GameName);
            Environment.Exit(0);
        }

        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string folder = Path.Combine(string.IsNullOrEmpty(local) ? Path.GetTempPath() : local, "SolciteEngine", "Logs", GameName);
            _session = new CrashSession(folder, GameName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"No log or crash report: {e.Message}");
            return;
        }

        Console.SetOut(_session.Tee(Console.Out));
        Console.SetError(_session.Tee(Console.Error));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _session.Close();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crashed(e.ExceptionObject as Exception);

        Log.Info($"{GameName}, SolciteEngine {Updater.CurrentVersion}. Log: {_session.LogFile}");
        foreach (var report in _session.Recovered) Log.Warn($"The previous run did not close normally: {report}");
    }

    private static void Crashed(Exception? error)
    {
        try
        {
            Console.Error.WriteLine(error);
            string report = _session!.WriteReport(error);
            Console.Error.WriteLine($"Crash report: {report}");
            if (!Environment.GetCommandLineArgs().Contains("--frames")) OpenWindow(report);   // a smoke test has nobody to read it
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"The crash report failed: {e.Message}");
        }
        _session?.Close();
        Environment.Exit(1);   // without the system's own crash dialog after ours
    }

    private static void OpenWindow(string report)
    {
        if (Environment.ProcessPath is not { } program) return;
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(program) == "dotnet" && Assembly.GetEntryAssembly()?.GetName().Name is { } name)
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, name + ".dll"));
        start.ArgumentList.Add(WindowArgument);
        start.ArgumentList.Add(report);
        using var process = Process.Start(start);
    }

    private static void ShowWindow(string report, string game)
    {
        try
        {
            using var window = new CrashReportWindow(report, game);
            window.Run();
        }
        catch (Exception e)
        {
            // Often why the game crashed too: no usable graphics. A plain message then.
            Console.Error.WriteLine(e);
            if (OperatingSystem.IsWindows())
                MessageBoxW(0, $"{game} crashed. A report was saved here:\n\n{report}", "Solcite Crash Report", 0x10);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
