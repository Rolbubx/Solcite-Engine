using System.Text.Json;
using System.Text.Json.Nodes;

namespace SolciteHub.Core;

/// <summary>A project as the list shows it.</summary>
public sealed record ProjectInfo(string Path, string Name, string Type, string? EngineVersion, DateTime LastOpenedUtc, bool Missing)
{
    public string ThumbnailFile => System.IO.Path.Combine(Path, "cache", "thumbnail.png");
}

/// <summary>The project list: the Hub's own, plus whatever the editor opened lately.</summary>
public sealed class ProjectLibrary(HubPaths paths, HubState state)
{
    public const string ProjectFileName = "infos.json";
    public const string FolderPrefix = "Project-";

    private sealed record RecentEntry(string Path, string Name, DateTime LastOpenedUtc);

    public static bool IsProjectFolder(string folder) => File.Exists(System.IO.Path.Combine(folder, ProjectFileName));

    /// <summary>Merges the editor's recent projects, then returns the list, the last opened first.</summary>
    public List<ProjectInfo> Load()
    {
        if (MergeRecent()) state.Save(paths);
        return state.Projects.OrderByDescending(p => p.LastOpenedUtc).Select(Read).ToList();
    }

    /// <summary>Adds a project folder. Returns an error message, or null when it was added.</summary>
    public string? Add(string folder)
    {
        folder = Normalize(folder);
        if (!IsProjectFolder(folder)) return $"No {ProjectFileName} in that folder: it is not a SolciteEngine project.";
        Touch(folder, DateTime.UtcNow);
        return null;
    }

    public void MarkOpened(string folder) => Touch(Normalize(folder), DateTime.UtcNow);

    /// <summary>Takes a project off the list. Its files stay where they are.</summary>
    public void Remove(string folder)
    {
        state.Projects.RemoveAll(p => HubPaths.PathComparer.Equals(p.Path, folder));
        state.Removed[folder] = DateTime.UtcNow;
        state.Save(paths);
    }

    private void Touch(string folder, DateTime when)
    {
        foreach (var key in state.Removed.Keys.Where(k => HubPaths.PathComparer.Equals(k, folder)).ToList()) state.Removed.Remove(key);
        var entry = state.Projects.FirstOrDefault(p => HubPaths.PathComparer.Equals(p.Path, folder));
        if (entry == null) state.Projects.Add(entry = new HubState.Project { Path = folder });
        entry.LastOpenedUtc = when;
        state.Save(paths);
    }

    private bool MergeRecent()
    {
        List<RecentEntry>? recent;
        try
        {
            if (!File.Exists(paths.EngineRecentProjects)) return false;
            recent = JsonSerializer.Deserialize<List<RecentEntry>>(File.ReadAllText(paths.EngineRecentProjects));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }

        bool changed = false;
        foreach (var r in recent ?? new List<RecentEntry>())
        {
            if (string.IsNullOrWhiteSpace(r.Path) || !IsProjectFolder(r.Path)) continue;
            var removed = state.Removed.FirstOrDefault(p => HubPaths.PathComparer.Equals(p.Key, r.Path));
            if (removed.Key != null)
            {
                if (r.LastOpenedUtc <= removed.Value) continue;
                state.Removed.Remove(removed.Key);
            }
            var entry = state.Projects.FirstOrDefault(p => HubPaths.PathComparer.Equals(p.Path, r.Path));
            if (entry == null) state.Projects.Add(entry = new HubState.Project { Path = r.Path });
            if (r.LastOpenedUtc <= entry.LastOpenedUtc) continue;
            entry.LastOpenedUtc = r.LastOpenedUtc;
            changed = true;
        }
        return changed;
    }

    private static ProjectInfo Read(HubState.Project entry)
    {
        string name = System.IO.Path.GetFileName(entry.Path);
        if (name.StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase)) name = name[FolderPrefix.Length..];
        string type = "Game";
        string? version = null;
        bool missing = !IsProjectFolder(entry.Path);
        if (!missing)
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(entry.Path, ProjectFileName))) is JsonObject info)
                {
                    if (info["Name"]?.ToString() is { Length: > 0 } n) name = n;
                    if (string.Equals(info["Type"]?.ToString(), "Animation", StringComparison.OrdinalIgnoreCase)) type = "Animation";
                    version = info["EngineVersion"]?.ToString();
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // a damaged project file: the folder name does as a name
            }
        }
        return new ProjectInfo(entry.Path, name, type, version, entry.LastOpenedUtc, missing);
    }

    private static string Normalize(string folder) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder.Trim().Trim('"')));

    /// <summary>The same rule as the editor's: letters, digits, spaces, '_' and '-'.</summary>
    public static string CleanName(string name) =>
        new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-').ToArray()).Trim();

    /// <summary>Checks a new project's name and place. Returns an error message, or null when the editor can create it.</summary>
    public static string? CheckNewProject(string location, string name)
    {
        string clean = CleanName(name);
        if (clean.Length == 0) return "Give the project a name (letters, digits, spaces, '_' and '-').";
        if (string.IsNullOrWhiteSpace(location)) return "Choose where to create the project.";
        string folder = System.IO.Path.Combine(location.Trim(), FolderPrefix + clean);
        if (File.Exists(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))
            return "That folder already exists and is not empty.";
        return null;
    }
}
