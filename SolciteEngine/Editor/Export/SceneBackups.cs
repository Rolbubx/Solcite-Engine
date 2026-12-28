using System.Globalization;
using SolciteEngine.Core;

namespace SolciteEngine.Editor.Export;

/// <summary>
/// Before a Save replaces the levels, the ones of the Save before are copied to <c>backups/&lt;date&gt;</c> in the project.
/// Only what exists nowhere else is kept (scenes, UI, terrains, grass, water, baked meshes), not the models and textures.
/// The folder ignores itself in git.
/// </summary>
internal static class SceneBackups
{
    public const string FolderName = "backups";
    public const int Kept = 20;   // auto-saves make them too
    private const string DateFormat = "yyyy-MM-dd HH-mm-ss";

    private static readonly string[] Data = { SceneFile.Folder, "Terrains", "Grass", "Water", "Meshes" };

    /// <summary>Copies the levels in <paramref name="paths"/>. Null if there are none, or they are the same as in the latest backup.</summary>
    public static string? Make(ProjectPaths paths)
    {
        var files = new List<(string From, string Name)>();
        if (!paths.IsLegacy)
        {
            // Encrypted as they are in the project
            var levels = Directory.EnumerateDirectories(paths.Scenes).SelectMany(SceneStore.LevelFiles);
            foreach (string file in (File.Exists(paths.SceneList) ? levels.Append(paths.SceneList) : levels))
                files.Add((file, Path.GetRelativePath(paths.Root, file)));
        }
        else foreach (string folder in Data.Select(d => Path.Combine(paths.GeneratedGame, "Assets", d)).Where(Directory.Exists))
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                files.Add((file, Path.GetRelativePath(paths.GeneratedGame, file)));
        // A game saved before scene files: its levels are in the code (.bak, so that no project compiles it)
        if (paths.IsLegacy && !File.Exists(paths.SceneList) && File.Exists(paths.GeneratedGameFile)) files.Add((paths.GeneratedGameFile, "Game.cs.bak"));
        if (files.Count == 0) return null;

        string root = Path.Combine(paths.Root, FolderName);
        Directory.CreateDirectory(root);
        string ignore = Path.Combine(root, ".gitignore");
        if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");

        var backups = All(root);
        if (backups.Count > 0 && Same(backups[^1], files)) return null;

        string target = Path.Combine(root, DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture));
        if (Directory.Exists(target)) return null;   // two Saves in one second
        foreach (var (from, name) in files)
        {
            string to = Path.Combine(target, name);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to);
        }
        foreach (string old in All(root).SkipLast(Kept)) Directory.Delete(old, recursive: true);
        return target;
    }

    /// <summary>The backups, oldest first. Other folders someone put there are left alone.</summary>
    private static List<string> All(string root) => Directory.EnumerateDirectories(root)
        .Where(d => DateTime.TryParseExact(Path.GetFileName(d), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        .OrderBy(d => d, StringComparer.Ordinal).ToList();

    private static bool Same(string backup, List<(string From, string Name)> files) =>
        Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Count() == files.Count &&
        files.All(f => Path.Combine(backup, f.Name) is var copy && File.Exists(copy) &&
                       new FileInfo(copy).Length == new FileInfo(f.From).Length &&
                       File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(f.From)));
}
