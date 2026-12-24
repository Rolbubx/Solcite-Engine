using System.Text.Json;

namespace SolciteEngine.Editor;

/// <summary>What <c>solcite-package.json</c> in a package's folder holds.</summary>
public sealed class InstalledPackage
{
    public string Repo { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string License { get; set; } = "";
    public string ArtLicense { get; set; } = "";
    public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Paths relative to the package's folder.</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>The package's own folder in the project.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Folder { get; set; } = "";
}

/// <summary>
/// The packages installed in a project, each in a folder of its own: <c>assets/Third-party/&lt;name&gt;/</c>. The folder is the
/// whole install (<c>solcite-package.json</c> in it says what it is), so removing a package is deleting its folder.
/// </summary>
public static class ThirdPartyPackages
{
    public const string ManifestName = "solcite-package.json";

    public sealed record Result(bool Success, string Message);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>The installed packages, by name. Folders without a readable manifest are not packages.</summary>
    public static List<InstalledPackage> Installed(ProjectPaths paths)
    {
        var list = new List<InstalledPackage>();
        if (!Directory.Exists(paths.ThirdParty)) return list;
        foreach (var folder in Directory.EnumerateDirectories(paths.ThirdParty))
            if (Read(folder) is { } package) list.Add(package);
        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static InstalledPackage? Read(string folder)
    {
        try
        {
            string file = Path.Combine(folder, ManifestName);
            if (!File.Exists(file) || JsonSerializer.Deserialize<InstalledPackage>(File.ReadAllText(file), Pretty) is not { } package) return null;
            package.Folder = folder;
            return package;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Installs a package, or replaces the version that is there. Refuses what <see cref="PackageRules.WhyRefused"/> refuses,
    /// and a folder that belongs to something else. The new version is written aside first, so a failure keeps the old one.
    /// </summary>
    public static Result Install(PackageInfo package, ProjectPaths paths)
    {
        if (PackageRules.WhyRefused(package) is { } reason) return new Result(false, $"{package.Name} was refused: {reason}");

        string name = PackageRules.FolderOf(package.Repo);
        string target = Path.Combine(paths.ThirdParty, name);
        var previous = Read(target);
        if (Directory.Exists(target) && !string.Equals(previous?.Repo, package.Repo, StringComparison.OrdinalIgnoreCase))
            return new Result(false, $"{package.Name} was not installed: {Shown(paths, target)} already exists and " +
                                     (previous == null ? "is not a package." : $"belongs to {previous.Repo}. Remove that one first."));

        string staging = Path.Combine(paths.Cache, "package-new"), old = Path.Combine(paths.Cache, "package-old");
        try
        {
            Delete(staging);
            Delete(old);
            var manifest = new InstalledPackage
            {
                Repo = package.Repo, Name = package.Name, Author = package.Author, Version = package.Version,
                Description = package.Description, License = package.License, ArtLicense = package.ArtLicense,
            };
            foreach (var file in package.Files)
            {
                string to = Path.Combine(staging, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllBytes(to, file.Data);
                manifest.Files.Add(file.Path);
                // An update keeps the identity of the files it replaces
                string reference = AssetDatabase.ReferenceFileOf(Path.Combine(target, file.Path));
                if (File.Exists(reference)) File.Copy(reference, AssetDatabase.ReferenceFileOf(to), overwrite: true);
            }
            File.WriteAllText(Path.Combine(staging, ManifestName), JsonSerializer.Serialize(manifest, Pretty));

            Directory.CreateDirectory(paths.ThirdParty);
            if (previous != null) Directory.Move(target, old);
            try { Directory.Move(staging, target); }
            catch when (previous != null)
            {
                Directory.Move(old, target);
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Result(false, $"{package.Name} was not installed: {e.Message}");
        }

        try { Delete(old); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* cleared by the next install */ }
        AssetDatabase.Sync(paths);
        return new Result(true, $"{package.Name} {package.Version} {(previous == null ? "installed" : "updated")} in {Shown(paths, target)}.");
    }

    /// <summary>Deletes a package's folder.</summary>
    public static Result Remove(InstalledPackage package, ProjectPaths paths)
    {
        // Only a direct sub-folder of Third-party that still is this package
        string folder = Path.GetFullPath(package.Folder);
        if (Path.GetDirectoryName(folder) != Path.GetFullPath(paths.ThirdParty) || Read(folder)?.Repo != package.Repo)
            return new Result(false, $"{package.Name} is no longer in {Shown(paths, folder)}.");
        try { Delete(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Result(false, $"Could not remove all of {package.Name}: {e.Message}");
        }
        AssetDatabase.Sync(paths);
        return new Result(true, $"{package.Name} removed.");
    }

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private static string Shown(ProjectPaths paths, string folder) => Path.GetRelativePath(paths.Root, folder).Replace('\\', '/');

    // ---- what the packages bring to the project --------------------------------------------------

    public static IEnumerable<string> ScriptFiles(ProjectPaths paths) => FilesWith(paths, ".cs");

    /// <summary>The folders in <c>Third-party/</c> that hold .shader files.</summary>
    public static IEnumerable<string> ShaderFolders(ProjectPaths paths) => FoldersOf(FilesWith(paths, ShaderLibrary.Extension));

    public static IEnumerable<string> PrefabFolders(ProjectPaths paths) => FoldersOf(FilesWith(paths, Prefab.Extension));

    private static IEnumerable<string> FilesWith(ProjectPaths paths, string extension) => Directory.Exists(paths.ThirdParty)
        ? Directory.EnumerateFiles(paths.ThirdParty, "*" + extension, SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
        : Enumerable.Empty<string>();

    private static IEnumerable<string> FoldersOf(IEnumerable<string> files) => files.Select(f => Path.GetDirectoryName(f)!).Distinct();
}
