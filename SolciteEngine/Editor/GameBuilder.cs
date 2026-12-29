using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SolciteEngine.Editor;

public enum BuildState { Idle, Running, Succeeded, Failed, Cancelled }

/// <summary>
/// Runs <c>dotnet publish</c> of the generated game, or the installed editor's own export, in the background and collects
/// what it prints, so the editor's Build window can show the progress without freezing. One build at a time.
/// </summary>
public sealed class GameBuilder
{
    /// <summary>The platforms a game can be published for (.NET runtime identifiers) and the names the Build window shows.</summary>
    public static readonly (string Rid, string Name)[] Platforms =
    {
        ("win-x64", "Windows x64"),
        ("linux-x64", "Linux x64"),
        ("osx-arm64", "macOS Apple silicon"),
        ("osx-x64", "macOS Intel"),
    };

    private const int MaxLines = 400;

    private readonly object _lock = new();
    private readonly List<string> _lines = new();
    private Process? _process;
    private Thread? _worker;
    private CancellationTokenSource? _cancel;
    private Stopwatch _clock = new();
    private bool _cancelled;

    public BuildState State { get; private set; } = BuildState.Idle;
    public bool IsRunning => State == BuildState.Running;

    /// <summary>The folder the finished game is in.</summary>
    public string OutputFolder { get; private set; } = "";

    public int ExitCode { get; private set; }
    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>A plain-words explanation when a failure is a known one (no SDK, no C++ tools, no network).</summary>
    public string? Hint { get; private set; }

    /// <summary>The runtime identifier of the machine the editor runs on (the Build window's default target).</summary>
    public static string HostPlatform()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        string rid = $"{os}-{arch}";
        return Platforms.Any(p => p.Rid == rid) ? rid : "linux-x64";
    }

    /// <summary>The <c>dotnet</c> that runs the editor (when started with it), else the one on the PATH.</summary>
    public static string DotnetHost() => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host : "dotnet";

    /// <summary>The command that builds the generated game for <paramref name="rid"/> into <paramref name="output"/>.</summary>
    public static ProcessStartInfo PublishCommand(string projectFile, string rid, string output)
    {
        var info = new ProcessStartInfo(DotnetHost()) { WorkingDirectory = Path.GetDirectoryName(projectFile)! };
        foreach (var arg in new[] { "publish", projectFile, "-c", "Release", "-r", rid, "-o", output, "--nologo", "-v", "minimal" }) info.ArgumentList.Add(arg);
        return info;
    }

    /// <summary>The last <paramref name="count"/> lines the build printed.</summary>
    public string[] LastLines(int count)
    {
        lock (_lock) return _lines.Skip(Math.Max(0, _lines.Count - count)).ToArray();
    }

    /// <summary>
    /// With the engine's sources a game is built by <c>dotnet publish</c>. The installed editor has none: it exports with a
    /// player, or downloads them for the time of a Native AOT build.
    /// </summary>
    public bool HasSources { get; } = ProjectPaths.Locate() != null;

    /// <summary>Why this editor cannot build with <paramref name="type"/>, or null. The installed editor has no Standard build.</summary>
    public static string? Refusal(bool hasSources, CompilationType type) => hasSources || type != CompilationType.Standard ? null
        : "Standard needs the engine's source code: the installed editor cannot build it. Pick ReadyToRun or Native AOT.";

    /// <summary>Builds the project's saved game into <c>builds/</c> in the project. Returns why it could not start, or null.</summary>
    public string? Build(ProjectPaths project, BuildSettings settings)
    {
        if (IsRunning) return "A build is already running.";
        string rid = settings.TargetPlatform();
        string output = Path.GetFullPath(Path.Combine(project.Root, "builds", $"{settings.ExecutableName()}-{rid}{(settings.Kind == BuildKind.Debug ? "-debug" : "")}"));
        try
        {
            if (Directory.Exists(output)) Directory.Delete(output, recursive: true);   // nothing of an older build stays behind
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Cannot clear {output}: {e.Message}. Close the game if it is running.";
        }

        bool started = HasSources
            ? Start(PublishCommand(Path.Combine(project.GeneratedGame, "GeneratedGame.csproj"), rid, output), output)
            : settings.Compilation == CompilationType.NativeAot
                ? Start((print, cancel) => Export.NativeAotExporter.Build(project, rid, output, print, cancel), output)
                : Start((print, cancel) => Export.PlayerExporter.Build(project, rid, output, print, cancel), output);
        return started ? null : $"The build could not start. {Hint}";
    }

    /// <summary>Starts <paramref name="command"/> (normally <see cref="PublishCommand"/>). Returns false if a build is already running.</summary>
    public bool Start(ProcessStartInfo command, string outputFolder)
    {
        if (IsRunning) return false;

        Reset(outputFolder);
        command.RedirectStandardOutput = true;
        command.RedirectStandardError = true;
        command.UseShellExecute = false;
        command.CreateNoWindow = true;

        Process process;
        try
        {
            process = new Process { StartInfo = command, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => Add(e.Data);
            process.ErrorDataReceived += (_, e) => Add(e.Data);
            process.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Add($"Cannot start '{command.FileName}': {e.Message}");
            Hint = "Building needs the .NET 8 SDK (dotnet) installed and on the PATH: https://dotnet.microsoft.com/download";
            State = BuildState.Failed;
            return false;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _process = process;
        _clock = Stopwatch.StartNew();
        State = BuildState.Running;

        new Thread(() =>
        {
            process.WaitForExit();   // also waits for the output to be read to its end
            _clock.Stop();
            ExitCode = process.ExitCode;
            State = _cancelled ? BuildState.Cancelled : process.ExitCode == 0 ? BuildState.Succeeded : BuildState.Failed;
            if (State == BuildState.Failed)
            {
                lock (_lock) Hint = Explain(string.Join("\n", _lines));
            }
            process.Dispose();
            _process = null;
        }) { IsBackground = true, Name = "Game build" }.Start();
        return true;
    }

    /// <summary>Runs <paramref name="work"/> (normally <see cref="Export.PlayerExporter.Build"/>), which prints its progress. Returns false if a build is already running.</summary>
    public bool Start(Action<Action<string>, CancellationToken> work, string outputFolder)
    {
        if (IsRunning) return false;

        Reset(outputFolder);
        var cancel = _cancel = new CancellationTokenSource();
        _clock = Stopwatch.StartNew();
        State = BuildState.Running;

        var worker = _worker = new Thread(() =>
        {
            var end = BuildState.Succeeded;
            try { work(Add, cancel.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { end = BuildState.Cancelled; }
            catch (Exception e)   // whatever it is, the editor goes on
            {
                foreach (var line in e.Message.Split('\n')) Add(line);
                Hint = (e as Export.ExportException)?.Hint;
                ExitCode = 1;
                end = BuildState.Failed;
            }
            _clock.Stop();
            State = end;
        }) { IsBackground = true, Name = "Game export" };
        worker.Start();
        return true;
    }

    /// <summary>Waits a while for a cancelled export to delete what it made, before the program ends.</summary>
    public void Wait(TimeSpan most) => _worker?.Join(most);

    private void Reset(string outputFolder)
    {
        lock (_lock) _lines.Clear();
        OutputFolder = outputFolder;
        Hint = null;
        ExitCode = 0;
        _cancelled = false;
        _cancel = null;
    }

    /// <summary>Stops the build (and everything it started).</summary>
    public void Cancel()
    {
        _cancel?.Cancel();
        if (_process is not { } process || !IsRunning) return;
        _cancelled = true;
        try { process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it just ended */ }
    }

    private void Add(string? line)
    {
        if (line == null) return;
        lock (_lock)
        {
            _lines.Add(line);
            if (_lines.Count > MaxLines) _lines.RemoveAt(0);
        }
    }

    /// <summary>Recognises the usual reasons a publish fails and says what to do.</summary>
    internal static string? Explain(string text)
    {
        if (text.Contains("Platform linker not found") || text.Contains("vswhere") || text.Contains("ILCompiler") && text.Contains("clang"))
            return "Native AOT needs the C++ build tools (Windows: Visual Studio \"Desktop development with C++\"; Linux: clang and zlib1g-dev). Or pick another Compilation type.";
        if (text.Contains("NU1101") || text.Contains("NU1301") || text.Contains("Unable to load the service index"))
            return "NuGet could not download the runtime for this platform: check the internet connection.";
        if (text.Contains("Cross-OS native compilation"))
            return "Native AOT can only build for the operating system the editor runs on. Pick ReadyToRun or Standard for this platform, or build on that system.";
        if (text.Contains("NETSDK1083") || text.Contains("NETSDK1094"))
            return "This platform cannot be built from here with this compilation type (ReadyToRun and Native AOT build for the system they run on). Try Standard, or build on that system.";
        return null;
    }

    /// <summary>Opens a folder in the file manager.</summary>
    public static void OpenFolder(string folder)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            else Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", $"\"{folder}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* no file manager here */ }
    }
}
