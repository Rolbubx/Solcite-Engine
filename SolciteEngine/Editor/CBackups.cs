using System.Globalization;
using SolciteEngine.Utils;

namespace SolciteEngine.Editor;

/// <summary>
/// Older versions of the C files (<c>.c</c> and <c>.h</c>), in <c>backups/C/&lt;file&gt;/&lt;date&gt;</c> in the project:
/// one each time the editor writes a file or finds it changed, so that a mistake can always be taken back.
/// </summary>
internal static class CBackups
{
    public const int Kept = 100;
    private const string DateFormat = "yyyy-MM-dd HH-mm-ss-fff";

    public static bool Covers(string file) =>
        file.EndsWith(".c", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".h", StringComparison.OrdinalIgnoreCase);

    /// <summary>Keeps the file as it is on disk now, unless the latest version kept is the same.</summary>
    public static void Keep(ProjectPaths? project, string file)
    {
        if (project == null || !Covers(file)) return;
        try
        {
            if (!File.Exists(file)) return;
            var content = File.ReadAllBytes(file);
            if (content.Length == 0) return;   // caught in the middle of being written
            string folder = Folder(project, file);
            var versions = All(folder);
            if (versions.Count > 0 && File.ReadAllBytes(versions[0].File).AsSpan().SequenceEqual(content)) return;

            Directory.CreateDirectory(folder);
            string ignore = Path.Combine(project.Root, Export.SceneBackups.FolderName, ".gitignore");
            if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");

            // two versions in one millisecond, or a clock set back: still after the latest
            var time = DateTime.Now;
            if (versions.Count > 0 && time <= versions[0].Time.AddMilliseconds(1)) time = versions[0].Time.AddMilliseconds(1);
            File.WriteAllBytes(Path.Combine(folder, time.ToString(DateFormat, CultureInfo.InvariantCulture) + Path.GetExtension(file)), content);
            foreach (var old in All(folder).Skip(Kept)) File.Delete(old.File);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not back up {Path.GetFileName(file)}: {e.Message}");
        }
    }

    /// <summary>The versions kept of a file, the latest first.</summary>
    public static List<(DateTime Time, string File)> Versions(ProjectPaths? project, string file) =>
        project == null || !Covers(file) ? new() : All(Folder(project, file));

    /// <summary>The versions of a file follow it when it is moved or renamed.</summary>
    public static void Moved(ProjectPaths project, string from, string to)
    {
        if (!Covers(from)) return;
        string old = Folder(project, from), now = Folder(project, to);
        if (Directory.Exists(old) && !Directory.Exists(now)) Directory.Move(old, now);
    }

    // By its place in the project: two scenes may each have a "common.h"
    private static string Folder(ProjectPaths project, string file)
    {
        string relative = Path.GetRelativePath(project.Root, Path.GetFullPath(file));
        return Path.Combine(project.Root, Export.SceneBackups.FolderName, "C",
            relative.Replace("..", "_").Replace('/', '~').Replace('\\', '~').Replace(':', '_'));
    }

    private static List<(DateTime Time, string File)> All(string folder)
    {
        var found = new List<(DateTime Time, string File)>();
        if (!Directory.Exists(folder)) return found;
        foreach (var file in Directory.EnumerateFiles(folder))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                found.Add((time, file));
        found.Sort((a, b) => b.Time.CompareTo(a.Time));
        return found;
    }
}
