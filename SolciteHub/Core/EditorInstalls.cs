using System.Diagnostics;

namespace SolciteHub.Core;

public enum InstallSource { Hub, WindowsInstaller, Downloader, Located }

/// <summary>An editor found on this machine.</summary>
public sealed record EditorInstall(string Folder, string Version, InstallSource Source, ReleaseChannel Channel = ReleaseChannel.Stable)
{
    /// <summary>Replaced by an update while it was open: left alone until closed, then deleted.</summary>
    public bool Old { get; init; }

    public (Version, ReleaseChannel, int) Order => ReleaseChannels.Order(Version, Channel);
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

    /// <summary>Says that an editor is not a stable version.</summary>
    public const string ChannelFile = "release-channel.txt";

    public static ReleaseChannel ReadChannel(string folder, string version)
    {
        string file = Path.Combine(folder, ChannelFile);
        return File.Exists(file) && Enum.TryParse(File.ReadAllText(file).Trim(), out ReleaseChannel channel) && Enum.IsDefined(channel)
            ? channel : ReleaseChannels.Of(version);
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
            string version = ReadVersion(folder);
            bool old = source == InstallSource.Hub && state.OldInstalls.Contains(folder, HubPaths.PathComparer);
            found.Add(new EditorInstall(folder, version, source, ReadChannel(folder, version)) { Old = old });
        }

        if (Directory.Exists(paths.Editors))
            foreach (var folder in Directory.GetDirectories(paths.Editors))
                if (!Path.GetFileName(folder).StartsWith('.')) Add(folder, InstallSource.Hub);
        Add(Path.Combine(paths.LocalData, "Programs", "SolciteEngine"), InstallSource.WindowsInstaller);
        Add(Path.Combine(paths.LocalData, "SolciteEngine"), InstallSource.Downloader);
        foreach (var folder in state.LocatedInstalls) Add(folder, InstallSource.Located);

        return found.OrderByDescending(i => i.Order).ToList();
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

    /// <summary>
    /// The release an update would install: the latest stable one with a package, when it is newer than the newest stable
    /// install (the newest of all, when none is stable). Null otherwise. A beta is only installed when asked for.
    /// </summary>
    public static EditorRelease? Update(IReadOnlyList<EditorInstall> installs, IEnumerable<EditorRelease> releases) =>
        Current(installs) is { } current
        && releases.Where(r => r.DownloadUrl != null && r.Channel == ReleaseChannel.Stable).MaxBy(r => r.Order) is { } latest
        && latest.Order.CompareTo(current.Order) > 0 ? latest : null;

    /// <summary>The install an update starts from. <paramref name="installs"/> is the newest first, as <see cref="Find"/> gives them.</summary>
    public static EditorInstall? Current(IReadOnlyList<EditorInstall> installs) =>
        installs.FirstOrDefault(i => i.Channel == ReleaseChannel.Stable && !i.Old) ?? installs.FirstOrDefault(i => !i.Old);

    /// <summary>
    /// The install an update replaces: the current one, if the Hub installed it. Null otherwise: the others are not the Hub's to delete.
    /// </summary>
    public static EditorInstall? Replaced(IReadOnlyList<EditorInstall> installs) =>
        Current(installs) is { } current
            ? installs.FirstOrDefault(i => i.Source == InstallSource.Hub && !i.Old && i.Version == current.Version)
            : null;

    /// <summary>Deletes <paramref name="old"/>, after handing its place as the default to <paramref name="replacement"/>.</summary>
    public void Replace(EditorInstall old, EditorInstall replacement)
    {
        if (IsDefault(old)) SetDefault(replacement);
        Remove(old);
    }

    /// <summary>Whether a program runs from this install. Deleting it then would break the work in it.</summary>
    internal Func<EditorInstall, bool> IsRunning { get; init; } = Running;

    private static bool Running(EditorInstall install)
    {
        string program = Path.GetFullPath(install.Executable);
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutableName)))
            using (process)
            {
                try
                {
                    if (HubPaths.PathComparer.Equals(process.MainModule?.FileName, program)) return true;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }   // gone, or not ours
            }
        return false;
    }

    /// <summary>
    /// <see cref="Replace"/>, unless <paramref name="old"/> is open: it is then kept as it is (renaming its files would stop it
    /// from restarting itself), shown as SolciteOld, and deleted by <see cref="DeleteClosed"/>. False in that case.
    /// </summary>
    public bool Retire(EditorInstall old, EditorInstall replacement)
    {
        if (!IsRunning(old)) { Replace(old, replacement); return true; }
        if (IsDefault(old)) SetDefault(replacement);
        if (!state.OldInstalls.Contains(old.Folder, HubPaths.PathComparer)) state.OldInstalls.Add(old.Folder);
        state.Save(paths);
        return false;
    }

    /// <summary>Deletes the old installs that are closed now.</summary>
    public void DeleteClosed()
    {
        if (state.OldInstalls.Count == 0) return;
        var installs = Find();
        foreach (var folder in state.OldInstalls.ToList())
        {
            var install = installs.FirstOrDefault(i => i.Old && HubPaths.PathComparer.Equals(i.Folder, folder));
            if (install != null)
            {
                if (IsRunning(install)) continue;
                try { Remove(install); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // next time
            }
            state.OldInstalls.Remove(folder);
            state.Save(paths);
        }
    }

    /// <summary>Whether two installs come with different licenses. False when either has none to compare.</summary>
    public static bool LicenseChanged(EditorInstall before, EditorInstall after)
    {
        string one = Path.Combine(before.Folder, "LICENSE"), two = Path.Combine(after.Folder, "LICENSE");
        return File.Exists(one) && File.Exists(two) && File.ReadAllText(one).ReplaceLineEndings() != File.ReadAllText(two).ReplaceLineEndings();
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

        state.OldInstalls.RemoveAll(f => HubPaths.PathComparer.Equals(f, install.Folder));
        if (IsDefault(install)) state.DefaultInstall = null;
        state.Save(paths);
    }

    /// <summary>The editor for a project: the version that opened it last, else the default one, else the newest stable one, else the newest.</summary>
    public EditorInstall? Pick(IReadOnlyList<EditorInstall> installs, string? projectVersion) =>
        installs.FirstOrDefault(i => !i.Old && projectVersion != null && i.Version == projectVersion)
        ?? installs.FirstOrDefault(IsDefault)
        ?? Current(installs);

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
