using System.Text.RegularExpressions;

namespace SolciteEngine.Editor;

/// <summary>One file of a package: its path inside the package (forward slashes) and its content.</summary>
public sealed record PackageFile(string Path, byte[] Data);

/// <summary>A package that can be installed: what the Packages window shows, and its files.</summary>
public sealed class PackageInfo
{
    /// <summary>The GitHub repository, <c>owner/name</c>: the package's identity.</summary>
    public required string Repo { get; init; }
    public required string Name { get; init; }
    public required string Author { get; init; }
    public required string Version { get; init; }
    public string Description { get; init; } = "";

    /// <summary>The SPDX id of the licence (<c>MIT</c>, <c>CC0-1.0</c>...); empty when the package has none.</summary>
    public string License { get; init; } = "";

    /// <summary>The licence of the art when it is not the one of the code; empty: <see cref="License"/> covers both.</summary>
    public string ArtLicense { get; init; } = "";

    /// <summary>A picture (png or jpg), or null.</summary>
    public byte[]? Preview { get; init; }

    /// <summary>
    /// A zip file of this computer (yours, or one that was given to you): it needs no licence. Its <see cref="Repo"/> is
    /// <c>local/&lt;name&gt;</c>.
    /// </summary>
    public bool Local { get; init; }

    /// <summary>The folder of the project the package was exported from, "" when unknown: its own paths name it.</summary>
    public string Root { get; init; } = "";

    public required IReadOnlyList<PackageFile> Files { get; init; }

    public bool HasCode => Files.Any(f => PackageRules.IsCode(f.Path));
    public bool HasArt => Files.Any(f => PackageRules.IsArt(f.Path));
    public string EffectiveArtLicense => ArtLicense.Length > 0 ? ArtLicense : License;
}

/// <summary>What a third-party package may be: its name, its files and its licences.</summary>
public static partial class PackageRules
{
    public sealed record Licence(string Id, string Name, string Url);

    /// <summary>The licences accepted for code (scripts and shaders).</summary>
    public static readonly IReadOnlyList<Licence> CodeLicences = new Licence[]
    {
        new("MIT", "MIT License", "https://opensource.org/license/mit"),
        new("Apache-2.0", "Apache License 2.0", "https://www.apache.org/licenses/LICENSE-2.0"),
        new("BSD-2-Clause", "BSD 2-Clause License", "https://opensource.org/license/bsd-2-clause"),
        new("BSD-3-Clause", "BSD 3-Clause License", "https://opensource.org/license/bsd-3-clause"),
        new("Zlib", "zlib License", "https://opensource.org/license/zlib"),
    };

    /// <summary>The licences accepted for art (textures, models, sounds...) on top of <see cref="CodeLicences"/>: many repositories have one licence for everything.</summary>
    public static readonly IReadOnlyList<Licence> ArtLicences = new Licence[]
    {
        new("CC0-1.0", "CC0 1.0 (public domain)", "https://creativecommons.org/publicdomain/zero/1.0/"),
        new("CC-BY-4.0", "Creative Commons Attribution 4.0", "https://creativecommons.org/licenses/by/4.0/"),
        new("CC-BY-3.0", "Creative Commons Attribution 3.0", "https://creativecommons.org/licenses/by/3.0/"),
        new("CC-BY-2.5", "Creative Commons Attribution 2.5", "https://creativecommons.org/licenses/by/2.5/"),
        new("CC-BY-2.0", "Creative Commons Attribution 2.0", "https://creativecommons.org/licenses/by/2.0/"),
    };

    private static readonly HashSet<string> ArtExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".hdr", ".cube", ".wav", ".ogg", ".mp3",
        ".fbx", ".gltf", ".glb", ".obj", ".dae", ".3ds", ".stl", ".ply", ".mesh",
    };

    public static bool IsCode(string path) => Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".c" or ".h" or ShaderLibrary.Extension;
    public static bool IsArt(string path) => ArtExtensions.Contains(Path.GetExtension(path));

    /// <summary>LICENSE, NOTICE and the like: their text goes into the CREDITS file of exported games.</summary>
    public static bool IsLicenceText(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is "" or ".txt" or ".md"
        && Path.GetFileNameWithoutExtension(path).ToUpperInvariant() is "LICENSE" or "LICENCE" or "NOTICE" or "COPYING";

    /// <summary>The licence with this SPDX id, or null when it is not an accepted one. Exact ids only: CC-BY-NC-4.0 is not CC-BY.</summary>
    public static Licence? FindLicence(string id) =>
        CodeLicences.Concat(ArtLicences).FirstOrDefault(l => l.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public const string LocalOwner = "local/";

    [GeneratedRegex(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_-][A-Za-z0-9._-]{0,99}\z")]
    private static partial Regex RepoPattern();

    [GeneratedRegex(@"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsDevice();

    /// <summary>True for <c>owner/name</c> with a name that is also a safe folder name.</summary>
    public static bool IsRepo(string repo) =>
        RepoPattern().IsMatch(repo) && !repo.EndsWith('.') && !WindowsDevice().IsMatch(FolderOf(repo));

    /// <summary>The package's folder in <c>Third-party/</c>: the name of its repository.</summary>
    public static string FolderOf(string repo) => repo[(repo.IndexOf('/') + 1)..];

    /// <summary>Why the package cannot be installed, or null when it can.</summary>
    public static string? WhyRefused(PackageInfo package)
    {
        if (!IsRepo(package.Repo)) return $"'{package.Repo}' is not a valid owner/name.";
        foreach (var file in package.Files)
            if (!IsSafeFile(file.Path)) return $"it contains '{file.Path}', which a package may not carry.";
        if (package.Local) return package.Files.Count == 0 ? "it has nothing to install." : null;
        if (!package.HasCode && !package.HasArt) return "it has no scripts, shaders or art to install.";
        if (package.HasCode && WhyNot(package.License, CodeLicences, "code", "MIT, Apache-2.0, BSD or zlib") is { } code) return code;
        if (package.HasArt && WhyNot(package.EffectiveArtLicense, ArtLicences.Concat(CodeLicences), "art", "CC0, CC-BY, MIT, Apache-2.0, BSD or zlib") is { } art) return art;
        return null;
    }

    private static string? WhyNot(string id, IEnumerable<Licence> accepted, string what, string names)
    {
        if (accepted.Any(l => l.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) return null;
        return string.IsNullOrWhiteSpace(id)
            ? $"it has no licence for its {what}. Accepted for {what}: {names}."
            : $"its {what} is under {id}. Accepted for {what}: {names}.";
    }

    internal static bool IsSafeFile(string path)
    {
        var parts = path.Split('/');
        if (parts.Any(p => p.Length == 0 || p.StartsWith('.') || p.EndsWith('.') || p.EndsWith(' ')
                           || p.IndexOfAny(new[] { '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || p.Any(char.IsControl)
                           || WindowsDevice().IsMatch(p))) return false;
        if (path.Equals(ThirdPartyPackages.ManifestName, StringComparison.OrdinalIgnoreCase)) return false;
        return IsLicenceText(path) || PackageImporter.AllowedExtensions.Contains(Path.GetExtension(path));
    }

    /// <summary>True if <paramref name="available"/> is a newer version than <paramref name="installed"/> (just another one, when they are no numbers).</summary>
    public static bool IsNewer(string available, string installed)
    {
        static Version? Parse(string text)
        {
            text = text.Trim().TrimStart('v', 'V').Split('-', '+')[0];
            return Version.TryParse(text.Contains('.') ? text : text + ".0", out var v)
                ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : null;
        }
        return Parse(available) is { } a && Parse(installed) is { } b ? a > b : available != installed;
    }
}
