using System.IO.Compression;
using System.Text.Json;

namespace SolciteEngine.Editor;

/// <summary>
/// SolcitePackages: a zip file named <c>SolcitePackage_&lt;name&gt;.zip</c> (or <c>.solcitepackage</c>) that carries scripts,
/// shaders and assets. Dropped on the editor, or picked in the Packages window, it is installed in
/// <c>Third-party/&lt;name&gt;</c> (see <see cref="ThirdPartyPackages"/>); <see cref="PackageExporter"/> makes one.
/// </summary>
public static class PackageImporter
{
    public const string FilePrefix = "SolcitePackage_";

    /// <summary>Extensions a package may carry. Binaries (.dll, .exe...) are refused.</summary>
    internal static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".shader", ".prefab", ".material", ".mesh", ".json", ".txt", ".md",
        ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".hdr", ".cube",
        ".wav", ".ogg", ".mp3",
        ".fbx", ".gltf", ".glb", ".bin", ".obj", ".mtl", ".dae", ".3ds", ".stl", ".ply",
    };

    /// <summary>What <c>packages/&lt;name&gt;.json</c> holds: a package installed before each had its own folder.</summary>
    public sealed class Manifest
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;
        /// <summary>As in <c>Scripts/Name.cs</c>, <c>Shaders/Custom/Name.shader</c>, or relative to the project's assets folder.</summary>
        public List<string> Files { get; set; } = new();
    }

    /// <summary>What the <c>package.json</c> of a zip holds; every field is optional.</summary>
    public sealed class Meta
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Description { get; set; } = "";
        public string Author { get; set; } = "";
        public string License { get; set; } = "";
        public string ArtLicense { get; set; } = "";
        /// <summary>The folder of the project it was exported from.</summary>
        public string Root { get; set; } = "";
    }

    public const string MetaFile = "package.json";

    /// <summary>The most a package may hold once unzipped.</summary>
    private const long MaxBytes = 1L << 30;

    internal static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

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
        // "(1)" is what a second download adds: it is the same package
        string name = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(path)[FilePrefix.Length..], @" \(\d+\)$", "");
        return new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
    }

    public static string ManifestFolder(ProjectPaths paths) => Path.Combine(paths.Root, "packages");

    /// <summary>The packages of a project that were installed the old way, into its usual folders.</summary>
    public static IReadOnlyList<Manifest> OldInstalls(ProjectPaths paths)
    {
        var list = new List<Manifest>();
        string folder = ManifestFolder(paths);
        if (!Directory.Exists(folder)) return list;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<Manifest>(File.ReadAllText(file), Pretty) is { } m)
                {
                    m.Name = Path.GetFileNameWithoutExtension(file);
                    list.Add(m);
                }
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return list;
    }

    /// <summary>Where the files an old manifest lists are now; what would be outside the project is left out.</summary>
    public static IEnumerable<string> FilesOf(IEnumerable<string> listed, ProjectPaths paths)
    {
        string root = Path.GetFullPath(paths.Root) + Path.DirectorySeparatorChar;
        foreach (var file in listed)
        {
            string path = file.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase) ? Path.Combine(paths.Scripts, file[8..])
                : file.StartsWith("Shaders/Custom/", StringComparison.OrdinalIgnoreCase) ? Path.Combine(paths.CustomShaders, file[15..])
                : Path.Combine(paths.Assets, file);
            if (Path.GetFullPath(path).StartsWith(root, StringComparison.Ordinal)) yield return Path.GetFullPath(path);
        }
    }

    /// <summary>Reads a package file: what it holds, or why it cannot be read. Nothing is written.</summary>
    public static (PackageInfo? Package, string Message) Read(string packageFile)
    {
        string file = Path.GetFileName(packageFile);
        string name = NameOf(packageFile);
        if (name.Length == 0 || !PackageRules.IsRepo(PackageRules.LocalOwner + name))
            return (null, $"'{file}': rename the package, its name after '{FilePrefix}' cannot be a folder.");
        try
        {
            using var zip = ZipFile.OpenRead(packageFile);
            var (read, files, ignored, tooBig) = ReadEntries(zip, "");
            if (tooBig) return (null, $"'{file}' is too big to be a package.");
            var meta = read ?? new Meta();
            if (files.Count == 0) return (null, $"Package '{name}' has nothing to install.");
            var package = new PackageInfo
            {
                Repo = PackageRules.LocalOwner + name, Name = name, Author = meta.Author ?? "", Version = meta.Version ?? "",
                Description = meta.Description ?? "", License = meta.License ?? "", ArtLicense = meta.ArtLicense ?? "",
                Root = meta.Root ?? "", Files = files, Local = true,
            };
            return (package, ignored == 0 ? "" : $"{ignored} file(s) of '{file}' left out: a package may not carry them.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return (null, $"'{file}' is not a valid package (zip): {e.Message}");
        }
    }

    /// <summary>The <c>package.json</c> (null when there is none to read) and the files of a zip, under <paramref name="top"/>.</summary>
    internal static (Meta? Meta, List<PackageFile> Files, int Ignored, bool TooBig) ReadEntries(ZipArchive zip, string top)
    {
        Meta? meta = null;
        var files = new List<PackageFile>();
        int ignored = 0;
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            string path = entry.FullName.Replace('\\', '/');
            if (!path.StartsWith(top, StringComparison.Ordinal)) continue;
            path = path[top.Length..];
            bool isMeta = path.Equals(MetaFile, StringComparison.OrdinalIgnoreCase);
            if (!isMeta && !PackageRules.IsSafeFile(path)) { ignored++; continue; }
            if ((total += entry.Length) > MaxBytes) return (null, files, ignored, true);
            using var bytes = new MemoryStream();
            using (var stream = entry.Open()) stream.CopyTo(bytes);
            if (!isMeta) files.Add(new PackageFile(path, bytes.ToArray()));
            else
                try { meta = JsonSerializer.Deserialize<Meta>(System.Text.Encoding.UTF8.GetString(bytes.ToArray()).TrimStart('\uFEFF'), Pretty); }
                catch (JsonException) { }
        }
        return (meta, files, ignored, false);
    }
}
