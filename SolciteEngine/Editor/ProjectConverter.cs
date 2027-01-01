using System.Globalization;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Editor.Export;

namespace SolciteEngine.Editor;

/// <summary>
/// Moves a project from the folders of before (<c>assets/</c>, <c>generated-game/</c>) to the current ones, and encrypts
/// its scenes. The whole project is copied to <c>backups/before-conversion-&lt;date&gt;</c> first, and put back from there
/// if anything fails.
/// </summary>
public static class ProjectConverter
{
    /// <summary>What is not the user's work: rebuilt, or a repository of its own.</summary>
    private static readonly string[] Skipped = { ".git", "cache", "builds", "renders", SceneBackups.FolderName };

    private static readonly string[] NewFolders = { ProjectPaths.AssetsFolder, ProjectPaths.SceneFolder, ProjectPaths.EngineFolder, ProjectPaths.SettingsFolder };

    /// <summary>Why the project cannot be converted as it is, or null.</summary>
    public static string? Problem(ProjectPaths project)
    {
        if (project.IsEngineSandbox) return "The engine's sandbox keeps its folders.";
        if (!project.IsLegacy) return "The project already has the new folders.";
        if (File.Exists(project.GeneratedGameFile) && !File.Exists(project.SceneList))
            return "Its levels are in the older format (C# code). Open it, press Save once, then convert it.";
        if (NewFolders.Any(f => Directory.Exists(Path.Combine(project.Root, f))))
            return $"The project already has a folder called {string.Join(" or ", NewFolders)}.";
        return null;
    }

    /// <summary>Converts the project. Returns it as it now is; null with the reason when it was left as it was.</summary>
    public static ProjectPaths? Convert(ProjectPaths project, out string message)
    {
        if (Problem(project) is { } problem) { message = problem; return null; }

        string root = project.Root;
        string backups = Path.Combine(root, SceneBackups.FolderName);
        string backup = Path.Combine(backups, "before-conversion-" + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture));
        try
        {
            Directory.CreateDirectory(backups);
            string ignore = Path.Combine(backups, ".gitignore");
            if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");
            CopyTopLevel(root, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            message = $"The project could not be copied first, so nothing was changed: {e.Message}";
            return null;
        }

        try
        {
            var converted = Move(project);
            message = $"Converted. The project as it was is in {Path.GetRelativePath(root, backup)} (not encrypted: delete it once you are happy).";
            return converted;
        }
        catch (Exception e)   // whatever it is, the project goes back to what it was
        {
            Restore(root, backup);
            message = $"The conversion failed and the project was put back as it was: {e.Message}";
            return null;
        }
    }

    private static ProjectPaths Move(ProjectPaths old)
    {
        string root = old.Root;
        string oldAssets = old.Assets, oldScripts = old.Scripts, oldShaders = old.CustomShaders, oldGame = old.GeneratedGame;
        string oldBuild = old.BuildSettingsFile, oldSettings = old.EditorSettingsFile, oldInput = old.InputFile;

        // The levels are read while everything is still where their paths say
        var scenes = new List<(string Name, JsonObject Data)>();
        var ui = new JsonObject();
        if (File.Exists(old.SceneList))
        {
            var game = SceneFile.Read(old.SceneList);
            if (game["ui"] is JsonObject found) ui = (JsonObject)found.DeepClone();
            foreach (var entry in (game["scenes"] as JsonArray ?? new()).Cast<JsonObject>())
                scenes.Add((entry["name"]!.ToString(), SceneFile.Read(Path.Combine(Path.GetDirectoryName(old.SceneList)!, entry["file"]!.ToString()))));
        }

        Directory.CreateDirectory(Path.Combine(root, ProjectPaths.SceneFolder));
        var project = ProjectPaths.Open(root, out string error) ?? throw new IOException(error);
        MoveFolder(oldScripts, project.Scripts);
        MoveFolder(oldShaders, project.CustomShaders);
        MoveFolder(oldAssets, project.Assets);
        MoveFile(oldBuild, project.BuildSettingsFile);
        MoveFile(oldSettings, project.EditorSettingsFile);
        MoveFile(oldInput, project.InputFile);
        foreach (var folder in new[] { project.Models, project.Textures, project.Sounds, project.Skybox, project.Prefabs, project.CustomShaders,
                                       project.Scripts, Path.GetDirectoryName(project.VersionControlFile)! })
            Directory.CreateDirectory(folder);
        AssetDatabase.Sync(project);

        var key = ProjectKeys.Create(project);
        string buildAssets = Path.Combine(oldGame, "Assets");
        var sources = Originals(project, buildAssets);
        if (scenes.Count > 0) SceneStore.Save(project, key, scenes, ui, buildAssets, sources);
        RewritePrefabs(project, buildAssets, sources);

        // Rebuilt by the next Save, with the levels encrypted
        if (Directory.Exists(oldGame)) Directory.Delete(oldGame, recursive: true);

        string ignore = Path.Combine(root, ".gitignore");
        var lines = File.Exists(ignore) ? File.ReadAllLines(ignore).ToList() : new List<string>();
        var wanted = VersionControl.DefaultIgnore.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !lines.Contains(l)).ToList();
        if (wanted.Count > 0) File.WriteAllLines(ignore, lines.Concat(wanted));
        return project;
    }

    /// <summary>The files of the saved game that are copies of files of S_Assets: the scenes are to name the originals.</summary>
    private static Dictionary<string, string> Originals(ProjectPaths project, string buildAssets)
    {
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(buildAssets)) return sources;
        var bySize = Directory.EnumerateFiles(project.Assets, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(AssetDatabase.ReferenceExtension, StringComparison.OrdinalIgnoreCase))
            .ToLookup(f => new FileInfo(f).Length);
        foreach (var built in Directory.EnumerateFiles(buildAssets, "*", SearchOption.AllDirectories))
        {
            var same = bySize[new FileInfo(built).Length].Where(f => AssetRefs.Same(built, f))
                .OrderByDescending(f => Path.GetFileName(f) == Path.GetFileName(built)).FirstOrDefault();
            if (same != null) sources["Assets/Game/" + Path.GetRelativePath(buildAssets, built).Replace('\\', '/')] = same;
        }
        return sources;
    }

    /// <summary>Prefabs may name files of the saved game, which is about to go: they name the files of S_Assets instead.</summary>
    private static void RewritePrefabs(ProjectPaths project, string buildAssets, IReadOnlyDictionary<string, string> sources)
    {
        if (!Directory.Exists(project.Prefabs)) return;
        var assets = new AssetRefs(project, buildAssets, sources);
        foreach (var file in Directory.GetFiles(project.Prefabs, "*.prefab", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            string changed = System.Text.RegularExpressions.Regex.Replace(text, "\"Assets/Game/([^\"\\\\]+)\"", match =>
                assets.Asset("Assets/Game/" + match.Groups[1].Value, match.Groups[1].Value) is { } asset
                    ? $"\"Assets/{Path.GetRelativePath(project.Assets, asset).Replace('\\', '/')}\""
                    : match.Value);
            if (changed != text) File.WriteAllText(file, changed);
        }
        AssetDatabase.Sync(project);
    }

    private static void MoveFolder(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Move(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var folder in Directory.GetDirectories(from)) MoveFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
        if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
    }

    private static void MoveFile(string from, string to)
    {
        if (!File.Exists(from)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: true);
    }

    private static void CopyTopLevel(string root, string backup)
    {
        Directory.CreateDirectory(backup);
        foreach (var file in Directory.GetFiles(root)) File.Copy(file, Path.Combine(backup, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(root))
            if (!Skipped.Contains(Path.GetFileName(folder))) CopyFolder(folder, Path.Combine(backup, Path.GetFileName(folder)));
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var folder in Directory.GetDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    private static void Restore(string root, string backup)
    {
        try
        {
            foreach (var folder in NewFolders.Select(f => Path.Combine(root, f)).Where(Directory.Exists)) Directory.Delete(folder, recursive: true);
            CopyFolder(backup, root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Utils.Log.Warn($"Could not put the project back: {e.Message}. Its copy is in {backup}.");
        }
    }
}
