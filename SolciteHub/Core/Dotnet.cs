using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SolciteHub.Core;

/// <summary>The runtime starts an editor; the SDK compiles one (and holds a runtime too).</summary>
public enum DotnetKind { Runtime, Sdk }

/// <summary>
/// Finds .NET on this machine, or installs a private copy into the Hub's folder: no administrator rights, and nothing
/// changes for the rest of the system.
/// </summary>
/// <param name="systemRoots">Where .NET may already be; null for the usual places.</param>
public sealed class Dotnet(HubPaths paths, IEnumerable<string>? systemRoots = null)
{
    private static string HostName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    public static string Host(string root) => Path.Combine(root, HostName);

    /// <summary>This platform's name in .NET's terms, e.g. win-x64.</summary>
    public static string Platform
    {
        get
        {
            string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            return $"{os}-{(RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64")}";
        }
    }

    /// <summary>The folder of a .NET that has this major version or a newer one, or null.</summary>
    public string? Find(DotnetKind kind, int major)
    {
        var own = Directory.Exists(paths.Dotnet)
            ? Directory.GetDirectories(paths.Dotnet).Where(f => !Path.GetFileName(f).StartsWith('.'))
            : [];
        return (systemRoots ?? SystemRoots()).Concat(own).FirstOrDefault(root => Has(root, kind, major));
    }

    public static bool Has(string root, DotnetKind kind, int major)
    {
        if (!File.Exists(Host(root))) return false;
        string versions = kind == DotnetKind.Sdk ? Path.Combine(root, "sdk") : Path.Combine(root, "shared", "Microsoft.NETCore.App");
        // An interrupted uninstall leaves empty version folders: look for the file that matters
        string file = kind == DotnetKind.Sdk ? "dotnet.dll" : "System.Private.CoreLib.dll";
        try
        {
            return Directory.Exists(versions) && Directory.GetDirectories(versions)
                .Any(v => EditorInstalls.ParseVersion(Path.GetFileName(v)).Major >= major && File.Exists(Path.Combine(v, file)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The major version of .NET an installed editor needs, or null when it carries its own.</summary>
    public static int? RequiredBy(string editorFolder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(editorFolder, "SolciteEngine.runtimeconfig.json")));
            if (doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("framework", out var framework))
                return EditorInstalls.ParseVersion(framework.GetProperty("version").GetString() ?? "").Major;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return null;
    }

    /// <summary>Downloads .NET from Microsoft, checks it and unpacks it. Returns its folder.</summary>
    public async Task<string> InstallAsync(DotnetKind kind, int major, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        string json = await Download.Http.GetStringAsync(
            $"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{major}.0/releases.json", cancel);
        var package = ParsePackage(json, kind, Platform) ?? throw new InvalidDataException($"Microsoft has no .NET {major} for {Platform}.");

        Directory.CreateDirectory(paths.Dotnet);
        string archive = Path.Combine(paths.Dotnet, "." + Guid.NewGuid().ToString("N"));
        try
        {
            await Download.FileAsync(package.Url, archive, progress, cancel);
            return await Task.Run(() => Unpack(archive, package, kind), cancel);
        }
        finally
        {
            try { File.Delete(archive); } catch (IOException) { }
        }
    }

    public sealed record Package(string Version, string Url, string Sha512);

    /// <summary>The newest package for this platform in Microsoft's list of releases.</summary>
    public static Package? ParsePackage(string json, DotnetKind kind, string platform)
    {
        using var doc = JsonDocument.Parse(json);
        string name = kind == DotnetKind.Sdk ? "sdk" : "runtime";
        string extension = platform.StartsWith("win") ? ".zip" : ".tar.gz";
        foreach (var release in doc.RootElement.GetProperty("releases").EnumerateArray())
        {
            if (!release.TryGetProperty(name, out var product) || product.ValueKind != JsonValueKind.Object) continue;
            string version = product.GetProperty("version").GetString() ?? "";
            if (!Releases.IsSafeVersion(version)) continue;
            foreach (var file in product.GetProperty("files").EnumerateArray())
                if (file.GetProperty("name").GetString() == $"dotnet-{name}-{platform}{extension}")
                    return new Package(version, file.GetProperty("url").GetString() ?? "", file.GetProperty("hash").GetString() ?? "");
        }
        return null;
    }

    /// <summary>Checks the archive and unpacks it into a folder of its own: a running editor may be using another version.</summary>
    public string Unpack(string archive, Package package, DotnetKind kind)
    {
        using (var stream = File.OpenRead(archive))
            if (!Convert.ToHexString(SHA512.HashData(stream)).Equals(package.Sha512, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The .NET download is damaged. Try again.");

        string name = $"{(kind == DotnetKind.Sdk ? "sdk" : "runtime")}-{package.Version}";
        string target = Path.Combine(paths.Dotnet, name), partial = Path.Combine(paths.Dotnet, $".{name}.partial");
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        try
        {
            Directory.CreateDirectory(partial);
            if (new Uri(package.Url).AbsolutePath.EndsWith(".zip")) ZipFile.ExtractToDirectory(archive, partial);
            else
            {
                using var gzip = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gzip, partial, overwriteFiles: false);
            }
            if (!Has(partial, kind, EditorInstalls.ParseVersion(package.Version).Major)) throw new InvalidDataException("The .NET package is incomplete.");
            // Only a damaged copy is still there: a good one would have been found instead of downloaded again
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(partial, target);
            return target;
        }
        finally
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        }
    }

    private static IEnumerable<string> SystemRoots()
    {
        var roots = new List<string?> { Environment.GetEnvironmentVariable("DOTNET_ROOT") };
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        else if (OperatingSystem.IsMacOS())
            roots.AddRange(["/usr/local/share/dotnet", "/opt/homebrew/opt/dotnet/libexec"]);
        else
            roots.AddRange(["/usr/share/dotnet", "/usr/lib/dotnet", "/usr/lib64/dotnet"]);
        if (home.Length > 0) roots.Add(Path.Combine(home, ".dotnet"));
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            roots.Add(RootOnPath(folder));

        // The 32-bit .NET cannot run the editor
        string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return roots.OfType<string>().Where(r => r.Length > 0 && !(x86.Length > 0 && r.StartsWith(x86, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The folder of the dotnet found here: /usr/bin/dotnet, for one, is a link to the real place.</summary>
    private static string? RootOnPath(string folder)
    {
        try
        {
            var host = new FileInfo(Path.Combine(folder, HostName));
            return host.Exists ? Path.GetDirectoryName(host.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? host.FullName) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
