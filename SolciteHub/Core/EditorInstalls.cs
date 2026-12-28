using System.Diagnostics;

namespace SolciteHub.Core;

public enum InstallSource { Hub, WindowsInstaller, Downloader, Located }

/// <summary>An editor found on this machine.</summary>
public sealed record EditorInstall(string Folder, string Version, InstallSource Source)
{
    public string Executable => Path.Combine(Folder, EditorInstalls.ExecutableName);
}

/// <summary>Finds, picks, starts and removes editor installs.</summary>
public sealed class EditorInstalls(HubPaths paths, HubState state)
{
    public static string ExecutableName => OperatingSystem.IsWindows() ? "SolciteEngine.exe" : "SolciteEngine";

    /// <summary>Whether this editor understands <c>--version-control</c>: an older one would ignore it without a word.</summary>
    public static bool SupportsVersionControl(EditorInstall install)
    {
        string file = Path.Combine(install.Folder, "editor-features.txt");
        return File.Exists(file) && File.ReadLines(file).Any(line => line.Trim() == "version-control");
    }

    public static bool IsEditorFolder(string folder) => File.Exists(Path.Combine(folder, ExecutableName));

    /// <summary>Every install, the newest version first.</summary>
    public List<EditorInstall> Find()
    {
        var found = new List<EditorInstall>();
        var seen = new HashSet<string>(HubPaths.PathComparer);
        void Add(string folder, InstallSource source)
        {
            if (!IsEditorFolder(folder) || !seen.Add(folder)) return;
            found.Add(new EditorInstall(folder, ReadVersion(folder), source));
        }

        if (Directory.Exists(paths.Editors))
            foreach (var folder in Directory.GetDirectories(paths.Editors))
                if (!Path.GetFileName(folder).StartsWith('.')) Add(folder, InstallSource.Hub);
        Add(Path.Combine(paths.LocalData, "Programs", "SolciteEngine"), InstallSource.WindowsInstaller);
        Add(Path.Combine(paths.LocalData, "SolciteEngine"), InstallSource.Downloader);
        foreach (var folder in state.LocatedInstalls) Add(folder, InstallSource.Located);

        return found.OrderByDescending(i => ParseVersion(i.Version)).ToList();
    }

    /// <summary>Adds a folder the user chose. Returns an error message, or null.</summary>
    public string? Locate(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!IsEditorFolder(folder)) return $"No {ExecutableName} in that folder.";
        if (!state.LocatedInstalls.Contains(folder, HubPaths.PathComparer)) state.LocatedInstalls.Add(folder);
        state.Save(paths);
        return null;
    }

    public void SetDefault(EditorInstall install)
    {
        state.DefaultInstall = install.Folder;
        state.Save(paths);
    }

    public bool IsDefault(EditorInstall install) => HubPaths.PathComparer.Equals(state.DefaultInstall, install.Folder);

    /// <summary>The release an update would install: the latest one with a package, when it is newer than every install. Null otherwise.</summary>
    public static EditorRelease? Update(IReadOnlyList<EditorInstall> installs, IEnumerable<EditorRelease> releases) =>
        installs.Count > 0 && releases.Where(r => r.DownloadUrl != null).MaxBy(r => ParseVersion(r.Version)) is { } latest
        && ParseVersion(latest.Version) > ParseVersion(installs[0].Version) ? latest : null;

    /// <summary>
    /// The install an update replaces: the newest one, if the Hub installed it. Null otherwise: the others are not the Hub's to delete.
    /// <paramref name="installs"/> is the newest first, as <see cref="Find"/> gives them.
    /// </summary>
    public static EditorInstall? Replaced(IReadOnlyList<EditorInstall> installs) =>
        installs.FirstOrDefault(i => i.Source == InstallSource.Hub && i.Version == installs[0].Version);

    /// <summary>Deletes <paramref name="old"/>, after handing its place as the default to <paramref name="replacement"/>.</summary>
    public void Replace(EditorInstall old, EditorInstall replacement)
    {
        if (IsDefault(old)) SetDefault(replacement);
        Remove(old);
    }

    /// <summary>Deletes a version the Hub installed; a located folder is only forgotten. Other installs are left alone.</summary>
    public void Remove(EditorInstall install)
    {
        if (install.Source == InstallSource.Hub)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(install.Folder)) ?? "";
            if (!HubPaths.PathComparer.Equals(parent, Path.GetFullPath(paths.Editors)))
                throw new InvalidOperationException("That folder is not one the Hub installed.");
            // Moved aside first: Windows refuses to move an editor that is running, so it is never left half deleted
            string aside = Path.Combine(parent, $".{Path.GetFileName(install.Folder)}.removed-{Guid.NewGuid():N}");
            Directory.Move(install.Folder, aside);
            try { Directory.Delete(aside, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // hidden: no longer an install
        }
        else if (install.Source == InstallSource.Located)
        {
            state.LocatedInstalls.RemoveAll(f => HubPaths.PathComparer.Equals(f, install.Folder));
        }
        else return;

        if (IsDefault(install)) state.DefaultInstall = null;
        state.Save(paths);
    }

    /// <summary>The editor for a project: the version that opened it last, else the default one, else the newest.</summary>
    public EditorInstall? Pick(IReadOnlyList<EditorInstall> installs, string? projectVersion) =>
        installs.FirstOrDefault(i => projectVersion != null && i.Version == projectVersion)
        ?? installs.FirstOrDefault(IsDefault)
        ?? installs.FirstOrDefault();

    /// <summary>Starts the editor with these arguments (after "--editor"), on the .NET in <paramref name="dotnetRoot"/> (null: it needs none).</summary>
    public static void Start(EditorInstall install, string? dotnetRoot, params string[] arguments) =>
        Process.Start(StartInfo(install, dotnetRoot, arguments))?.Dispose();

    /// <summary>The editor's arguments for a new project.</summary>
    public static List<string> NewProjectArguments(string location, string name, bool animation, bool versionControl)
    {
        var arguments = new List<string> { "--new-project", location, name };
        if (animation) arguments.Add("--animation");
        if (versionControl) arguments.Add("--version-control");
        return arguments;
    }

    internal static ProcessStartInfo StartInfo(EditorInstall install, string? dotnetRoot, params string[] arguments)
    {
        // CreateNoWindow: the editor is a console program, and Windows would open a terminal beside it
        var start = new ProcessStartInfo(install.Executable) { WorkingDirectory = install.Folder, UseShellExecute = false, CreateNoWindow = true };
        if (dotnetRoot != null) start.Environment["DOTNET_ROOT"] = dotnetRoot;
        start.ArgumentList.Add("--editor");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    public static string ReadVersion(string folder)
    {
        // The assembly first: an editor that updated itself leaves installed-version.txt behind
        string dll = Path.Combine(folder, "SolciteEngine.dll");
        if (File.Exists(dll) && FileVersionInfo.GetVersionInfo(dll).ProductVersion is { Length: > 0 } product)
            return product.Split('+')[0];
        string file = Path.Combine(folder, "installed-version.txt");
        return File.Exists(file) ? File.ReadAllText(file).Trim().TrimStart('v') : "unknown";
    }

    public static Version ParseVersion(string text) =>
        System.Version.TryParse(text.TrimStart('v').Split('-', '+')[0], out var version) ? version : new Version(0, 0);
}
