using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SolciteHub.Core;

/// <summary>A <c>solcite://add?repo=owner/name</c> link. Any web page can open one, so nothing but this exact form is accepted.</summary>
public static partial class PackageLink
{
    public const string Scheme = "solcite";

    // The same rule as the editor's PackageRules.IsRepo
    [GeneratedRegex(@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_-][A-Za-z0-9._-]{0,99}\z")]
    private static partial Regex RepoPattern();

    [GeneratedRegex(@"/(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsDevice();

    public static bool IsLink(string argument) => argument.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);

    public static bool IsRepo(string repo) => RepoPattern().IsMatch(repo) && !repo.EndsWith('.') && !WindowsDevice().IsMatch(repo);

    /// <summary>The <c>owner/name</c> the link asks to add, or null when the link is not valid.</summary>
    public static string? ParseAdd(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Scheme || uri.Host != "add"
            || uri.AbsolutePath is not ("" or "/") || uri.UserInfo.Length > 0 || !uri.IsDefaultPort || uri.Fragment.Length > 0) return null;
        const string start = "?repo=";
        if (!uri.Query.StartsWith(start, StringComparison.Ordinal)) return null;
        string repo = Uri.UnescapeDataString(uri.Query[start.Length..]);
        return IsRepo(repo) ? repo : null;
    }
}

/// <summary>
/// "My packages": the list the editor's Packages window shows (<c>my-packages.json</c>, next to the editor's recent projects).
/// Adding a package only writes its name here; installing is done in the editor, project by project.
/// </summary>
public sealed class MyPackages(HubPaths paths)
{
    public sealed record Entry(string Repo, DateTime AddedUtc);

    public List<Entry> Load()
    {
        if (!File.Exists(paths.MyPackages)) return new List<Entry>();
        try
        {
            return (JsonSerializer.Deserialize<List<Entry?>>(File.ReadAllText(paths.MyPackages)) ?? new()).OfType<Entry>().ToList();
        }
        catch (JsonException)
        {
            File.Copy(paths.MyPackages, paths.MyPackages + ".damaged", overwrite: true);   // the next Add would erase it for good
            return new List<Entry>();
        }
    }

    public bool Contains(string repo) => Load().Any(e => string.Equals(e.Repo, repo, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds <c>owner/name</c> to the list, unless it is there already.</summary>
    public void Add(string repo)
    {
        if (!PackageLink.IsRepo(repo)) throw new ArgumentException($"'{repo}' is not a valid owner/name.");
        var list = Load();
        if (list.Any(e => string.Equals(e.Repo, repo, StringComparison.OrdinalIgnoreCase))) return;
        list.Add(new Entry(repo, DateTime.UtcNow));

        Directory.CreateDirectory(Path.GetDirectoryName(paths.MyPackages)!);
        string temporary = paths.MyPackages + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, paths.MyPackages, overwrite: true);
    }
}

/// <summary>Makes the system open <c>solcite://</c> links with this Hub, for the current user (no admin rights needed).</summary>
public static class LinkRegistration
{
    private const string DesktopFile = "solcite-hub-links.desktop";

    /// <summary>Done at every start: the Hub is a folder the user unzips, and may have moved.</summary>
    public static void Register(HubPaths paths)
    {
        // Started as "dotnet SolciteHub.dll": there is no Hub program to register
        if (Environment.ProcessPath is not { } program || Path.GetFileNameWithoutExtension(program) != "SolciteHub") return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + PackageLink.Scheme);
                key.SetValue("", "URL:Solcite Hub");
                key.SetValue("URL Protocol", "");
                using var command = key.CreateSubKey(@"shell\open\command");
                command.SetValue("", $"\"{program}\" \"%1\"");
            }
            else if (OperatingSystem.IsLinux())
            {
                string file = Path.Combine(paths.LocalData, "applications", DesktopFile), content = DesktopEntry(program);
                if (File.Exists(file) && File.ReadAllText(file) == content) return;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, content);
                Process.Start(new ProcessStartInfo("xdg-mime") { ArgumentList = { "default", DesktopFile, "x-scheme-handler/" + PackageLink.Scheme } })?.Dispose();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        {
            Trace.WriteLine($"solcite:// links are not registered: {e.Message}");   // the Hub works without them
        }
    }

    public static string DesktopEntry(string program)
    {
        // In Exec, a quoted argument escapes these four, and the file format doubles backslashes once more
        string quoted = Regex.Replace(program, "[\"`$\\\\]", @"\$0").Replace(@"\", @"\\").Replace("%", "%%");
        return $"[Desktop Entry]\nType=Application\nName=Solcite Hub\nExec=\"{quoted}\" %u\nMimeType=x-scheme-handler/{PackageLink.Scheme};\nNoDisplay=true\n";
    }
}
