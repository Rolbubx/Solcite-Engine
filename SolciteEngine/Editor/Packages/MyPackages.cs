using System.Text.Json;

namespace SolciteEngine.Editor;

/// <summary>
/// The user's "My packages" list. Solcite Hub writes it (<c>my-packages.json</c> in the engine's user data folder) when the user
/// accepts a <c>solcite://add?repo=owner/name</c> link, and the editor's Packages window adds to it too. Being listed installs nothing.
/// </summary>
public static class MyPackages
{
    private sealed record Entry(string Repo, DateTime AddedUtc);

    public static string FilePath => Path.Combine(Core.ShaderCache.UserDataFolder, "my-packages.json");

    /// <summary>Adds <c>owner/name</c>, unless it is there already.</summary>
    public static void Add(string repo, string? file = null)
    {
        var entries = Entries(file ??= FilePath);
        if (entries.Any(e => string.Equals(e.Repo, repo, StringComparison.OrdinalIgnoreCase))) return;
        entries.Add(new Entry(repo, DateTime.UtcNow));
        Save(entries, file);
    }

    public static void Remove(string repo, string? file = null)
    {
        var entries = Entries(file ??= FilePath);
        if (entries.RemoveAll(e => string.Equals(e.Repo, repo, StringComparison.OrdinalIgnoreCase)) > 0) Save(entries, file);
    }

    private static List<Entry> Entries(string file)
    {
        if (!File.Exists(file)) return new List<Entry>();
        try { return (JsonSerializer.Deserialize<List<Entry?>>(File.ReadAllText(file)) ?? new()).OfType<Entry>().ToList(); }
        catch (JsonException)
        {
            File.Copy(file, file + ".damaged", overwrite: true);   // writing the list would erase it for good
            return new List<Entry>();
        }
    }

    private static void Save(List<Entry> entries, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    /// <summary>The repositories in the list, the last added first.</summary>
    public static List<string> Load(string? file = null)
    {
        file ??= FilePath;
        try
        {
            if (!File.Exists(file)) return new List<string>();
            var entries = JsonSerializer.Deserialize<List<Entry?>>(File.ReadAllText(file)) ?? new List<Entry?>();
            return entries.OfType<Entry>().Where(e => PackageRules.IsRepo(e.Repo ?? "")).OrderByDescending(e => e.AddedUtc)
                .Select(e => e.Repo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new List<string>();
        }
    }
}

/// <summary>A row of the Packages window: a package of the list, one that is installed in the project, or both.</summary>
public sealed record PackageRow(string Repo, PackageInfo? Available, InstalledPackage? Installed)
{
    public string Name => Available?.Name ?? Installed?.Name ?? PackageRules.FolderOf(Repo);
    public string Author => Available?.Author is { Length: > 0 } a ? a : Installed?.Author is { Length: > 0 } b ? b : IsLocal ? "From a file" : Repo[..Repo.IndexOf('/')];
    public bool IsLocal => Repo.StartsWith(PackageRules.LocalOwner, StringComparison.OrdinalIgnoreCase);
    public bool HasUpdate => Available != null && Installed != null && PackageRules.IsNewer(Available.Version, Installed.Version);

    /// <summary>The list's packages, then those installed in the project that are not in it (a teammate's, say).</summary>
    public static List<PackageRow> List(IEnumerable<string> repos, Func<string, PackageInfo?> find, IReadOnlyList<InstalledPackage> installed) =>
        repos.Concat(installed.Select(i => i.Repo).Where(PackageRules.IsRepo)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(repo => new PackageRow(repo, find(repo), installed.FirstOrDefault(i => i.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase))))
            .ToList();
}
