using System.Text.Json;

namespace SolciteHub.Core;

/// <summary>Where the Hub and the engine keep their per-user files. <paramref name="localData"/> is %LocalAppData% (or ~/.local/share).</summary>
public sealed class HubPaths(string localData)
{
    public string LocalData { get; } = localData;
    public string HubData => Path.Combine(LocalData, "SolciteHub");
    public string StateFile => Path.Combine(HubData, "hub.json");

    /// <summary>The editor versions the Hub installed, one folder each.</summary>
    public string Editors => Path.Combine(HubData, "Editors");

    /// <summary>The packages the user added (see <see cref="Core.MyPackages"/>); the editor reads it.</summary>
    public string MyPackages => Path.Combine(LocalData, "SolciteEngine", "my-packages.json");

    /// <summary>The copies of .NET the Hub installed, one folder each.</summary>
    public string Dotnet => Path.Combine(HubData, "Dotnet");

    /// <summary>Source code being compiled.</summary>
    public string Builds => Path.Combine(HubData, "Builds");

    /// <summary>The editor's own recent projects (see the engine's RecentProjects.cs).</summary>
    public string EngineRecentProjects => Path.Combine(LocalData, "SolciteEngine", "recent-projects.json");

    public static HubPaths ForCurrentUser()
    {
        // The same fallback as the engine, so both find the same folders
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            root = Path.Combine(string.IsNullOrEmpty(home) ? Path.GetTempPath() : home, ".local", "share");
        }
        return new HubPaths(root);
    }

    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>What the Hub remembers, in <c>hub.json</c>.</summary>
public sealed class HubState
{
    /// <summary>A project in the list, and when it was last opened (from the Hub or from the editor).</summary>
    public sealed class Project
    {
        public string Path { get; set; } = "";
        public DateTime LastOpenedUtc { get; set; }
    }

    public List<Project> Projects { get; set; } = new();

    /// <summary>Projects taken off the list, with the time: the editor's recent list only brings one back if opened since.</summary>
    public Dictionary<string, DateTime> Removed { get; set; } = new();

    /// <summary>Editor folders the user pointed the Hub to.</summary>
    public List<string> LocatedInstalls { get; set; } = new();

    public string? DefaultInstall { get; set; }

    /// <summary>The news banner the user closed (<see cref="News.Id"/>).</summary>
    public string? ClosedNews { get; set; }

    /// <summary>The program the Hub's shortcuts were made for (<see cref="Shortcuts"/>).</summary>
    public string? ShortcutTarget { get; set; }

    /// <summary>
    /// Whether the Hub updates itself and the editor on its own. Only ticked once the user agreed that the license may change
    /// and that an automatic update accepts the new one.
    /// </summary>
    public bool AutoUpdate { get; set; }

    /// <summary>The Hub version the last automatic update tried: it is not tried twice, or a failed one would restart for ever.</summary>
    public string? TriedHub { get; set; }

    /// <summary>The license of an automatic update differs from the one before: its page, until the user has seen it.</summary>
    public string? NewLicense { get; set; }

    /// <summary>Editor folders replaced while they were open: deleted once closed.</summary>
    public List<string> OldInstalls { get; set; } = new();

    public static HubState Load(HubPaths paths)
    {
        try
        {
            if (File.Exists(paths.StateFile))
                return JsonSerializer.Deserialize<HubState>(File.ReadAllText(paths.StateFile)) ?? new HubState();
        }
        catch (JsonException)
        {
            // keep the damaged file aside: the next Save would otherwise erase the list for good
            try { File.Copy(paths.StateFile, paths.StateFile + ".damaged", overwrite: true); } catch (IOException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new HubState();
    }

    public void Save(HubPaths paths)
    {
        Directory.CreateDirectory(paths.HubData);
        string temporary = paths.StateFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, paths.StateFile, overwrite: true);
    }
}
