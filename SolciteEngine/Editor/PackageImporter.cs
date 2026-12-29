using System.IO.Compression;
using System.Text.Json;

namespace SolciteEngine.Editor;

/// <summary>
/// SolcitePackages: a zip file named <c>SolcitePackage_&lt;name&gt;.zip</c> (or <c>.solcitepackage</c>) that carries scripts,
/// shaders and assets. Drop it on the editor and its files land in the project's usual folders:
/// <code>
/// Scripts/    *.cs            -> the project's shared scripts (ProjectPaths.Scripts)
/// Shaders/    *.shader        -> the project's shaders    (a Shaders/Custom/ prefix is accepted too)
/// Models/ Textures/ Sounds/ Prefabs/ Skybox/  (sub-folders kept) -> the same folders in the project's assets
/// </code>
/// The install is listed in <c>packages/&lt;name&gt;.json</c> at the project root (name, version, files), so installing the same
/// package again updates it, and a file that belongs to the project or to another package is never overwritten.
/// </summary>
public static class PackageImporter
{
    public const string FilePrefix = "SolcitePackage_";

    /// <summary>Extensions a package may carry. Binaries (.dll, .exe...) are refused.</summary>
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".shader", ".prefab", ".material", ".mesh", ".json", ".txt", ".md",
        ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".hdr", ".cube",
        ".wav", ".ogg", ".mp3",
        ".fbx", ".gltf", ".glb", ".bin", ".obj", ".mtl", ".dae", ".3ds", ".stl", ".ply",
    };

    /// <summary>The result of an install.</summary>
    public sealed record Result(bool Success, string Message, string Name = "", int Installed = 0, bool ScriptsChanged = false, bool ShadersChanged = false);

    /// <summary>What <c>packages/&lt;name&gt;.json</c> holds.</summary>
    public sealed class Manifest
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;
        /// <summary>As in <c>Scripts/Name.cs</c>, <c>Shaders/Custom/Name.shader</c>, or relative to the project's assets folder.</summary>
        public List<string> Files { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>True for a file named <c>SolcitePackage_*.zip</c> or <c>SolcitePackage_*.solcitepackage</c>.</summary>
    public static bool IsPackageFile(string path)
    {
        string name = Path.GetFileName(path);
        string ext = Path.GetExtension(name);
        return name.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(name).Length > FilePrefix.Length
               && (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) || ext.Equals(".solcitepackage", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The package name from its file name (<c>SolcitePackage_Water.zip</c> gives <c>Water</c>), reduced to letters, digits, _ and -.</summary>
    public static string NameOf(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path)[FilePrefix.Length..];
        return new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
    }

    public static string ManifestFolder(ProjectPaths paths) => Path.Combine(paths.Root, "packages");

    /// <summary>The packages installed in a project.</summary>
    public static IReadOnlyList<Manifest> Installed(ProjectPaths paths)
    {
        var list = new List<Manifest>();
        string folder = ManifestFolder(paths);
        if (!Directory.Exists(folder)) return list;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try { if (JsonSerializer.Deserialize<Manifest>(File.ReadAllText(file), Pretty) is { } m) list.Add(m); }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return list;
    }

    /// <summary>Installs a package file into a project.</summary>
    public static Result Install(string packageFile, ProjectPaths paths)
    {
        string name = NameOf(packageFile);
        if (name.Length == 0) return new Result(false, $"'{Path.GetFileName(packageFile)}': the package has no name after '{FilePrefix}'.");

        ZipArchive zip;
        try { zip = ZipFile.OpenRead(packageFile); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new Result(false, $"'{Path.GetFileName(packageFile)}' is not a valid package (zip): {e.Message}", name);
        }

        using (zip)
        {
            string manifestPath = Path.Combine(ManifestFolder(paths), name + ".json");
            var previous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(manifestPath))
            {
                try { foreach (var f in JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), Pretty)?.Files ?? new()) previous.Add(f); }
                catch (Exception e) when (e is IOException or JsonException) { }
            }

            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in Installed(paths).Where(m => !m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                foreach (var f in other.Files) owned.Add(f);

            var info = new Manifest { Name = name };
            var infoEntry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("package.json", StringComparison.OrdinalIgnoreCase));
            if (infoEntry != null)
            {
                try
                {
                    using var reader = new StreamReader(infoEntry.Open());
                    var meta = JsonSerializer.Deserialize<Manifest>(reader.ReadToEnd(), Pretty);
                    info.Version = meta?.Version ?? "";
                    info.Description = meta?.Description ?? "";
                }
                catch (JsonException) { }
            }

            string root = Path.GetFullPath(paths.Root);
            var skipped = new List<string>();
            int ignored = 0;
            bool scripts = false, shaders = false;

            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0 || entry.FullName.Equals("package.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryMap(entry.FullName, paths, out string target, out string relative))
                {
                    ignored++;
                    continue;
                }

                string full = Path.GetFullPath(target);
                // never write outside the project (zip-slip, absolute paths)
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) { ignored++; continue; }

                bool exists = File.Exists(full);
                if (exists && (owned.Contains(relative) || !previous.Contains(relative)))
                {
                    skipped.Add(relative);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                entry.ExtractToFile(full, overwrite: true);
                info.Files.Add(relative);
                if (relative.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase)) scripts = true;
                if (relative.StartsWith("Shaders/", StringComparison.OrdinalIgnoreCase)) shaders = true;
            }

            if (info.Files.Count == 0 && skipped.Count == 0)
                return new Result(false, $"Package '{name}' has nothing to install (expected Scripts/, Shaders/, Models/, Textures/, Sounds/, Prefabs/ or Skybox/ folders).", name);

            Directory.CreateDirectory(ManifestFolder(paths));
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(info, Pretty));
            AssetDatabase.Sync(paths);

            string message = $"Package '{name}'{(info.Version.Length > 0 ? " v" + info.Version : "")}: {info.Files.Count} file(s) installed";
            if (skipped.Count > 0) message += $", {skipped.Count} kept as they were because the project already has them ({string.Join(", ", skipped.Take(3))}{(skipped.Count > 3 ? "..." : "")})";
            if (ignored > 0) message += $", {ignored} ignored (unknown folder or file type)";
            return new Result(true, message + ".", name, info.Files.Count, scripts, shaders);
        }
    }

    /// <summary>Maps a zip entry (<c>Scripts/Foo.cs</c>) to its place in the project. False if the entry does not belong in a package.</summary>
    private static bool TryMap(string entryPath, ProjectPaths paths, out string target, out string relative)
    {
        target = relative = "";
        var parts = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Any(p => p is "." or ".." || p.StartsWith('.') || p.Contains(':'))) return false;
        if (!AllowedExtensions.Contains(Path.GetExtension(parts[^1]))) return false;

        string file = parts[^1];
        string[] rest = parts[1..];
        // Its name in the manifest, which stays the same if the project is converted to the new folders
        relative = parts[0].ToLowerInvariant() switch
        {
            "scripts" => "Scripts/" + file,
            "shaders" => "Shaders/Custom/" + file,
            var folder => char.ToUpperInvariant(folder[0]) + folder[1..] + "/" + string.Join('/', rest),
        };
        switch (parts[0].ToLowerInvariant())
        {
            case "scripts":
                if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return false;
                target = Path.Combine(paths.Scripts, file); // the compiler reads this folder flat
                return true;
            case "shaders":
                if (!file.EndsWith(ShaderLibrary.Extension, StringComparison.OrdinalIgnoreCase)) return false;
                target = Path.Combine(paths.CustomShaders, file);
                return true;
            case "models": target = Path.Combine(new[] { paths.Models }.Concat(rest).ToArray()); return true;
            case "textures": target = Path.Combine(new[] { paths.Textures }.Concat(rest).ToArray()); return true;
            case "sounds": target = Path.Combine(new[] { paths.Sounds }.Concat(rest).ToArray()); return true;
            case "prefabs": target = Path.Combine(new[] { paths.Prefabs }.Concat(rest).ToArray()); return true;
            case "skybox": target = Path.Combine(new[] { paths.Skybox }.Concat(rest).ToArray()); return true;
            default: return false;
        }
    }
}
