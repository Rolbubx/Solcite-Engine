using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

namespace SolciteHub.Core;

/// <summary>
/// The Hub replacing itself with the Hub of a newer release. A running program cannot be overwritten everywhere (Windows
/// locks it), so the new Hub is unpacked aside and started with <see cref="ApplyArgument"/>: it waits for the old one to
/// exit, copies itself over it and starts it again.
/// </summary>
public sealed class SelfUpdate(HubPaths paths)
{
    public const string ApplyArgument = "--apply-update";
    public const string FailedArgument = "--update-failed";

    private string Staging => Path.Combine(paths.HubData, "Update");

    private static string ExecutableName => OperatingSystem.IsWindows() ? "SolciteHub.exe" : "SolciteHub";

    /// <summary>A published Hub is one file. A Hub run from source is not the Hub's to replace.</summary>
    public static bool IsPackaged => string.IsNullOrEmpty(typeof(SelfUpdate).Assembly.Location);

    public static string CurrentVersion =>
        typeof(SelfUpdate).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    /// <summary>The latest stable release with a Hub for this system, when it is newer than <paramref name="current"/>. Null otherwise.</summary>
    public static EditorRelease? Newer(string current, IEnumerable<EditorRelease> releases) =>
        releases.Where(r => r.HubUrl != null && r.Channel == ReleaseChannel.Stable).MaxBy(r => r.Order) is { } latest
        && latest.Order.CompareTo(ReleaseChannels.Order(current, ReleaseChannels.Of(current))) > 0 ? latest : null;

    /// <summary>Downloads and unpacks the release's Hub. Returns its program, to start with <see cref="ApplyStartInfo"/>.</summary>
    public async Task<string> DownloadAsync(EditorRelease release, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (release.HubUrl == null) throw new InvalidOperationException($"{release.Version} has no Hub for this system.");
        CleanUp();
        Directory.CreateDirectory(Staging);
        string zip = Path.Combine(Staging, "hub.zip");
        await Download.FileAsync(release.HubUrl, zip, progress, cancel, release.HubSize);
        return await Task.Run(() => Unpack(zip), cancel);
    }

    internal string Unpack(string zip)
    {
        string files = Path.Combine(Staging, "files");
        ZipFile.ExtractToDirectory(zip, files);   // refuses entries that would land outside the folder
        string program = Path.Combine(files, ExecutableName);
        if (!File.Exists(program)) throw new InvalidDataException("The package holds no Hub.");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(program, File.GetUnixFileMode(program) | UnixFileMode.UserExecute);
        return program;
    }

    /// <summary>Throws when the Hub's folder cannot be written to, before anything is downloaded or closed.</summary>
    public static void CheckWritable(string program)
    {
        string probe = program + ".probe";
        File.WriteAllText(probe, "");
        File.Delete(probe);
    }

    /// <summary>Starts the unpacked Hub so that it replaces <paramref name="target"/> once process <paramref name="pid"/> is gone.</summary>
    public static ProcessStartInfo ApplyStartInfo(string unpacked, string target, int pid)
    {
        var start = new ProcessStartInfo(unpacked) { UseShellExecute = false };
        start.ArgumentList.Add(ApplyArgument);
        start.ArgumentList.Add(target);
        start.ArgumentList.Add(pid.ToString());
        return start;
    }

    /// <summary>What the unpacked Hub does: waits, copies, and starts <paramref name="target"/> again, updated or not.</summary>
    public static void ApplyAndRestart(string target, int pid)
    {
        string? error = null;
        try
        {
            using var old = Process.GetProcessById(pid);
            old.WaitForExit(30_000);
        }
        catch (ArgumentException) { }   // already gone
        try { Apply(AppContext.BaseDirectory, target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }

        var start = new ProcessStartInfo(target) { UseShellExecute = false };
        if (error != null)
        {
            start.ArgumentList.Add(FailedArgument);
            start.ArgumentList.Add(error);
        }
        Process.Start(start)?.Dispose();
    }

    /// <summary>
    /// Copies the Hub in <paramref name="source"/> over <paramref name="target"/>, which keeps its name. The program is
    /// copied beside it first and moved in at once: a full disk never leaves half a Hub.
    /// </summary>
    internal static void Apply(string source, string target, int attempts = 40)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(target))!, next = target + ".new";
        File.Copy(Path.Combine(source, ExecutableName), next, overwrite: true);
        try
        {
            // Windows holds the file a moment after the process is gone, and an antivirus may too
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(next, target, overwrite: true); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < attempts) { Thread.Sleep(250); }
            }
        }
        finally
        {
            File.Delete(next);
        }
        foreach (var file in Directory.GetFiles(source))   // the licences
            if (Path.GetFileName(file) != ExecutableName)
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
    }

    /// <summary>Deletes what the last update left.</summary>
    public void CleanUp()
    {
        try { if (Directory.Exists(Staging)) Directory.Delete(Staging, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // still running: next time
    }
}
