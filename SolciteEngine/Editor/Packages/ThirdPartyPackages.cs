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

    /// <summary>A package installed by dropping a zip, before packages had a folder of their own: listed in <c>packages/</c>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Old { get; set; }

    /// <summary>The package's folder in the assets (for an old one, the file that lists it).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Folder { get; set; } = "";
}

/// <summary>
/// The packages installed in a project, each in a folder of its own: <c>Third-party/&lt;name&gt;</c> in the Project panel. On
/// disk its scripts go with the project's scripts, its shaders with the shaders and the rest in the assets, where the
/// compiler, the shader library and the build already look. <c>solcite-package.json</c> in the assets' folder says what it
/// is. Removing a package moves its folder to <c>backups/Trash</c>.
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
        if (Directory.Exists(paths.ThirdParty))
            foreach (var folder in Directory.EnumerateDirectories(paths.ThirdParty))
                if (Read(folder) is { } package) list.Add(package);
        foreach (var old in PackageImporter.OldInstalls(paths))
            list.Add(new InstalledPackage
            {
                Repo = PackageRules.LocalOwner + old.Name, Name = old.Name, Version = old.Version, Description = old.Description,
                InstalledUtc = old.InstalledUtc, Files = old.Files, Old = true,
                Folder = Path.Combine(PackageImporter.ManifestFolder(paths), old.Name + ".json"),
            });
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
    /// Installs a package, or replaces the version that is there (which goes to <c>backups/Trash</c>). Refuses what
    /// <see cref="PackageRules.WhyRefused"/> refuses, a folder that belongs to something else, and a script, shader, prefab
    /// or material that the project already has under the same name. The new version is written aside first.
    /// </summary>
    public static Result Install(PackageInfo package, ProjectPaths paths)
    {
        if (PackageRules.WhyRefused(package) is { } reason) return new Result(false, $"{package.Name} was refused: {reason}");

        string name = PackageRules.FolderOf(package.Repo);
        string folder = ProjectPaths.ThirdPartyFolder + "/" + name;
        string target = Path.Combine(paths.ThirdParty, name);
        var installed = Installed(paths);
        if (installed.Any(p => p.Old && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return new Result(false, $"{package.Name} was not installed: an older install of it is in the project. Remove it first, in the Packages window.");
        var previous = Read(target);
        var files = new ProjectFiles(paths);
        var roots = files.Roots;
        bool there = roots.Any(r => Directory.Exists(Path.Combine(r.Path, folder)));
        if (there && !string.Equals(previous?.Repo, package.Repo, StringComparison.OrdinalIgnoreCase))
            return new Result(false, $"{package.Name} was not installed: {folder} already exists and " +
                                     (previous == null ? "is not a package." : $"belongs to {previous.Repo}. Remove that one first."));
        if (Taken(package, files, folder) is { Count: > 0 } taken)
            return new Result(false, $"{package.Name} was not installed: the project already has {string.Join(", ", taken.Take(3))}{(taken.Count > 3 ? "..." : "")}.");

        string staging = Path.Combine(paths.Cache, "package-new");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            var manifest = new InstalledPackage
            {
                Repo = package.Repo, Name = package.Name, Author = package.Author, Version = package.Version,
                Description = package.Description, License = package.License, ArtLicense = package.ArtLicense,
            };
            var moved = NewPaths(package, folder);
            foreach (var file in package.Files)
            {
                string kind = KindOf(file.Path);
                string to = Path.Combine(staging, kind, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllBytes(to, IsText(file.Path) ? Repoint(file.Data, moved) : file.Data);
                manifest.Files.Add(file.Path);
                // An update keeps the identity of the files it replaces
                string reference = AssetDatabase.ReferenceFileOf(Path.Combine(target, file.Path));
                if (kind == "assets" && File.Exists(reference)) File.Copy(reference, AssetDatabase.ReferenceFileOf(to), overwrite: true);
            }
            Directory.CreateDirectory(Path.Combine(staging, "assets"));
            File.WriteAllText(Path.Combine(staging, "assets", ManifestName), JsonSerializer.Serialize(manifest, Pretty));

            if (there) files.Delete(null, folder);   // the version before, with what was changed in it
            foreach (var (kind, root) in new[] { ("assets", paths.Assets), ("scripts", paths.Scripts), ("shaders", paths.CustomShaders) })
            {
                string from = Path.Combine(staging, kind);
                if (!Directory.Exists(from)) continue;
                Directory.CreateDirectory(Path.Combine(root, ProjectPaths.ThirdPartyFolder));
                Directory.Move(from, Path.Combine(root, folder));
            }
            Directory.Delete(staging, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Result(false, $"{package.Name} was not installed: {e.Message}");
        }

        AssetDatabase.Sync(paths);
        string version = package.Version.Length > 0 ? " " + package.Version : "";
        return new Result(true, $"{package.Name}{version} {(previous == null ? "installed" : "updated")} in {folder}." +
                                (previous == null ? "" : " The version before is in backups/Trash."));
    }

    /// <summary>Takes a package out of the project, into <c>backups/Trash</c>.</summary>
    public static Result Remove(InstalledPackage package, ProjectPaths paths)
    {
        try
        {
            var files = new ProjectFiles(paths);
            if (package.Old)
            {
                foreach (var file in PackageImporter.FilesOf(package.Files, paths).Where(File.Exists))
                    files.Delete(new ProjectFiles.Entry(file, "", new ProjectFiles.Root(paths.Assets, ProjectFiles.RootKind.Assets)), null);
                File.Delete(package.Folder);
            }
            else
            {
                // Only a direct sub-folder of Third-party that still is this package
                string folder = Path.GetFullPath(package.Folder);
                if (Path.GetDirectoryName(folder) != Path.GetFullPath(paths.ThirdParty) || Read(folder)?.Repo != package.Repo)
                    return new Result(false, $"{package.Name} is no longer in {ProjectPaths.ThirdPartyFolder}.");
                files.Delete(null, ProjectPaths.ThirdPartyFolder + "/" + Path.GetFileName(folder));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Result(false, $"Could not remove all of {package.Name}: {e.Message}");
        }
        AssetDatabase.Sync(paths);
        return new Result(true, $"{package.Name} removed (moved to backups/Trash).");
    }

    /// <summary>Where a file of a package goes: <c>scripts</c>, <c>shaders</c> or <c>assets</c>.</summary>
    private static string KindOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".cs" or ".c" or ".h" => "scripts",
        ShaderLibrary.Extension => "shaders",
        _ => "assets",
    };

    /// <summary>The names the scenes and the compiler know a file by: two of the same cannot live together.</summary>
    private static List<string> Taken(PackageInfo package, ProjectFiles files, string folder)
    {
        var named = new[] { ".cs", ".c", ShaderLibrary.Extension, Prefab.Extension, MaterialLibrary.Extension };
        var mine = files.Scan().Files.Where(f => !(f.Folder + "/").StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name).Where(n => !n.StartsWith('_')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return package.Files.Select(f => Path.GetFileName(f.Path))
            .Where(n => named.Contains(Path.GetExtension(n).ToLowerInvariant()) && mine.Contains(n)).ToList();
    }

    /// <summary>What a package's own files are called by where it was made, and by here ("Assets/...", as the engine stores paths).</summary>
    private static List<(string Old, string New)> NewPaths(PackageInfo package, string folder)
    {
        string from = package.Root.Length > 0 ? package.Root.Trim('/') + "/" : "";
        var moved = package.Files.Where(f => KindOf(f.Path) == "assets")
            .Select(f => ($"Assets/{from}{f.Path}", $"Assets/{folder}/{f.Path}")).ToList();
        if (from.Length > 0) moved.Add(($"Assets/{from}", $"Assets/{folder}/"));   // a path a script puts together
        return moved.OrderByDescending(m => m.Item1.Length).ToList();
    }

    private static bool IsText(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".c" or ".h" or ShaderLibrary.Extension or Prefab.Extension or MaterialLibrary.Extension or ".json";

    private static byte[] Repoint(byte[] data, List<(string Old, string New)> moved)
    {
        string text = System.Text.Encoding.Latin1.GetString(data), before = text;   // byte for byte: only ASCII parts are searched
        foreach (var (old, now) in moved)
        {
            string find = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(old));
            string put = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(now));
            // only a whole path, not the end of another one; and never twice
            text = System.Text.RegularExpressions.Regex.Replace(text, "(?<=[\"'])" + System.Text.RegularExpressions.Regex.Escape(find), put.Replace("$", "$$"));
        }
        return text == before ? data : System.Text.Encoding.Latin1.GetBytes(text);
    }
}
