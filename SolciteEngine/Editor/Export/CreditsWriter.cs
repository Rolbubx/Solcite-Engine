using System.Text;

namespace SolciteEngine.Editor.Export;

/// <summary>Writes the <c>CREDITS.txt</c> an exported game ships: the author, the licence and its text for every installed package.</summary>
public static class CreditsWriter
{
    public const string FileName = "CREDITS.txt";

    /// <summary>The credits of the project's installed packages, or null when it has none.</summary>
    public static string? Write(ProjectPaths paths, List<string> warnings)
    {
        // Your own package files have nobody to credit
        var packages = ThirdPartyPackages.Installed(paths)
            .Where(p => !p.Old && (!p.Repo.StartsWith(PackageRules.LocalOwner) || p.License.Length > 0 || p.ArtLicense.Length > 0)).ToList();
        if (packages.Count == 0) return null;

        var text = new StringBuilder("CREDITS\n\n");
        text.Append(paths.Name).Append(" uses the third-party packages below. Each keeps its own licence.\n");
        foreach (var package in packages)
        {
            text.Append('\n').Append('-', 80).Append("\n\n");
            text.Append($"{package.Name} {package.Version}, by {package.Author}\n");
            if (!package.Repo.StartsWith(PackageRules.LocalOwner)) text.Append($"https://github.com/{package.Repo}\n");
            if (package.ArtLicense.Length > 0) text.Append($"Code: {Describe(package.License)}\nArt: {Describe(package.ArtLicense)}\n");
            else text.Append($"Licence: {Describe(package.License)}\n");

            bool found = false;
            foreach (var file in Directory.EnumerateFiles(package.Folder, "*", SearchOption.AllDirectories)
                         .Where(PackageRules.IsLicenceText).OrderBy(f => f, StringComparer.Ordinal))
            {
                found = true;
                text.Append('\n').Append(File.ReadAllText(file).ReplaceLineEndings("\n").Trim()).Append('\n');
            }
            // CC0 asks for nothing and CC-BY for a link; the code licences want their own text to go along
            if (!found && PackageRules.CodeLicences.Any(l => l.Id.Equals(package.License, StringComparison.OrdinalIgnoreCase) || l.Id.Equals(package.ArtLicense, StringComparison.OrdinalIgnoreCase)))
                warnings.Add($"{package.Name} has no licence file: {FileName} only links to its licence, add the text yourself.");
        }
        return text.ToString();
    }

    private static string Describe(string id) =>
        PackageRules.FindLicence(id) is { } licence ? $"{licence.Name}, {licence.Url}" : id.Length > 0 ? id : "none given";
}
