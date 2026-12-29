using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SolciteEngine.Editor;

/// <summary>
/// Makes a <c>SolcitePackage_&lt;name&gt;.zip</c> out of a folder of the Project panel, with every kind of file it shows there
/// (scripts, shaders, assets), in the same sub-folders. It goes to <c>exports/</c> in the project, to be dropped on another.
/// </summary>
public static class PackageExporter
{
    public const string OutputFolder = "exports";

    /// <summary>The file, what it holds, and what to know before using it elsewhere.</summary>
    public sealed record Result(bool Success, string Message, string File = "", IReadOnlyList<string>? Warnings = null);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>A name a package file can have, made from the name of a folder.</summary>
    public static string CleanName(string name) => new(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());

    public static Result Export(ProjectPaths paths, string folder, string name)
    {
        if (name.Length == 0 || CleanName(name) != name || !PackageRules.IsRepo(PackageRules.LocalOwner + name))
            return new Result(false, "Use letters, digits, _ and - in a package's name.");
        folder = folder.Trim('/');
        if (folder.Length == 0) return new Result(false, "Choose a folder to export.");

        var tree = new ProjectFiles(paths);
        var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // in the package -> on disk
        var left = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in tree.Roots)
        {
            string directory = Path.Combine(root.Path, folder);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
                string leaf = Path.GetFileName(file);
                if (!seen.Add(Path.GetFullPath(file)) || leaf.StartsWith('.') || leaf.EndsWith(AssetDatabase.ReferenceExtension, StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals(ThirdPartyPackages.ManifestName, StringComparison.OrdinalIgnoreCase)
                    || relative.Equals(PackageImporter.MetaFile, StringComparison.OrdinalIgnoreCase)
                    || root.Kind == ProjectFiles.RootKind.Scripts && leaf.StartsWith('_')) continue;
                if (!PackageRules.IsSafeFile(relative) || !files.TryAdd(relative, file)) left.Add(relative);
            }
        }
        if (files.Count == 0) return new Result(false, $"There is nothing to export in {folder}.");

        var warnings = new List<string>();
        if (left.Count > 0) warnings.Add($"Left out, a package cannot carry them: {Some(left)}.");
        try
        {
            var missing = Outside(paths, tree, folder, files);
            if (missing.Count > 0) warnings.Add($"The package uses files that are not in {folder}: {Some(missing)}. Move them into it and export again.");

            string output = Path.Combine(paths.Root, OutputFolder);
            Directory.CreateDirectory(output);
            string zipFile = Path.Combine(output, $"{PackageImporter.FilePrefix}{name}.zip");
            var meta = new PackageImporter.Meta { Name = name, Version = NextVersion(zipFile), Root = folder };
            File.Delete(zipFile + ".tmp");
            using (var zip = ZipFile.Open(zipFile + ".tmp", ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry(PackageImporter.MetaFile).Open()))
                    writer.Write(JsonSerializer.Serialize(meta, Pretty));
                foreach (var (relative, file) in files) zip.CreateEntryFromFile(file, relative);
            }
            File.Move(zipFile + ".tmp", zipFile, overwrite: true);
            return new Result(true, $"Package {name} {meta.Version}: {files.Count} file(s) in {OutputFolder}/{Path.GetFileName(zipFile)}.", zipFile, warnings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Result(false, $"Could not export the package: {e.Message}");
        }
    }

    private static string Some(List<string> names) => string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" and {names.Count - 5} more" : "");

    /// <summary>1.0 the first time, then one more than the export it replaces.</summary>
    private static string NextVersion(string zipFile)
    {
        if (!File.Exists(zipFile)) return "1.0";
        var previous = PackageImporter.Read(zipFile).Package?.Version;
        return Version.TryParse(previous, out var v) ? $"{v.Major}.{v.Minor + 1}" : "1.0";
    }

    /// <summary>What the exported files name that stays behind: asset paths, and scripts, shaders and materials by their name.</summary>
    private static List<string> Outside(ProjectPaths paths, ProjectFiles tree, string folder, SortedDictionary<string, string> files)
    {
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var exported = files.Values.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = tree.Scan().Files.Where(f => !exported.Contains(Path.GetFullPath(f.Path))).ToList();
        ILookup<string, string> Named(params string[] extensions) =>
            others.Where(f => extensions.Contains(f.Extension)).ToLookup(f => f.Stem, f => f.Name, StringComparer.OrdinalIgnoreCase);
        var scripts = Named(".cs", ".c");
        var shaders = Named(Core.ShaderLibrary.Extension);
        var materials = Named(Core.MaterialLibrary.Extension);

        foreach (var (_, file) in files)
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".cs" or ".prefab" or ".material" or ".json")) continue;
            string text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, "[\"']Assets/([^\"'\r\n]+)[\"']"))
            {
                string path = Path.GetFullPath(Path.Combine(paths.Assets, m.Groups[1].Value));
                if (File.Exists(path) && !exported.Contains(path)) missing.Add("Assets/" + m.Groups[1].Value);
            }
            if (extension == ".cs")
            {
                foreach (var script in scripts)
                    if (Regex.IsMatch(text, $@"\b{Regex.Escape(script.Key)}\b")) missing.Add(script.First());
                continue;
            }
            foreach (Match m in Regex.Matches(text, "\"(type|shader|customShader|material)\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                var names = m.Groups[1].Value.ToLowerInvariant() switch { "type" => scripts, "material" => materials, _ => shaders };
                if (names.Contains(m.Groups[2].Value)) missing.Add(names[m.Groups[2].Value].First());
            }
        }
        return missing.ToList();
    }
}
