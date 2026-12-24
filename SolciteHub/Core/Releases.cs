using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SolciteHub.Core;

/// <summary>An editor package published on GitHub.</summary>
public sealed record EditorRelease(string Version, string DownloadUrl, long Size, DateTime PublishedUtc);

/// <summary>Lists the editor releases and installs one into the Hub's Editors folder.</summary>
public sealed class Releases(HubPaths paths)
{
    private const string Repository = "Rolbubx/Solcite-Engine";
    private static readonly HttpClient Http = CreateClient();

    public async Task<List<EditorRelease>> ListAsync()
    {
        string json = await Http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases?per_page=30");
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        return Parse(json, os, arch);
    }

    /// <summary>The releases that have an editor zip for this platform, the newest version first.</summary>
    public static List<EditorRelease> Parse(string json, string os, string arch)
    {
        var releases = new List<EditorRelease>();
        using var doc = JsonDocument.Parse(json);
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            string version = (release.GetProperty("tag_name").GetString() ?? "").TrimStart('v');
            // The version names a folder: nothing but a plain version number gets through
            if (version.Length == 0 || !version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') || version.StartsWith('.')) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                string name = (asset.GetProperty("name").GetString() ?? "").ToLowerInvariant();
                if (!name.EndsWith(".zip") || !name.Contains("editor") || !name.Contains($"{os}-{arch}")) continue;
                releases.Add(new EditorRelease(version, asset.GetProperty("browser_download_url").GetString() ?? "",
                    asset.GetProperty("size").GetInt64(), release.GetProperty("published_at").GetDateTime()));
                break;
            }
        }
        return releases.OrderByDescending(r => EditorInstalls.ParseVersion(r.Version)).ToList();
    }

    public async Task InstallAsync(EditorRelease release, IProgress<double>? progress = null)
    {
        Directory.CreateDirectory(paths.Editors);
        string zip = Path.Combine(paths.Editors, $".{release.Version}.zip");
        try
        {
            using (var response = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? release.Size;
                await using var input = await response.Content.ReadAsStreamAsync();
                await using var output = File.Create(zip);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    if (total > 0) progress?.Report((double)done / total);
                }
            }
            await Task.Run(() => Unpack(zip, release.Version));
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    /// <summary>Unpacks a package beside the installs, and only moves it into place once it is complete.</summary>
    public void Unpack(string zipPath, string version)
    {
        string partial = Path.Combine(paths.Editors, $".{version}.partial");
        string target = Path.Combine(paths.Editors, version);
        if (Directory.Exists(target)) throw new IOException($"{version} is already installed.");
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        try
        {
            Directory.CreateDirectory(partial);
            // Refuses entries that would land outside the folder
            ZipFile.ExtractToDirectory(zipPath, partial);
            if (!EditorInstalls.IsEditorFolder(partial)) throw new InvalidDataException("The package holds no editor.");
            if (!OperatingSystem.IsWindows())
            {
                string exe = Path.Combine(partial, EditorInstalls.ExecutableName);
                File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
            File.WriteAllText(Path.Combine(partial, "installed-version.txt"), "v" + version);
            Directory.Move(partial, target);
        }
        finally
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SolciteHub");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
