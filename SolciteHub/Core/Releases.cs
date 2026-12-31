using System.IO.Compression;
using System.Text.Json;

namespace SolciteHub.Core;

/// <summary>
/// A release published on GitHub. <paramref name="DownloadUrl"/> is null when it has no editor package for this platform,
/// <paramref name="HubUrl"/> when it has no Hub.
/// </summary>
public sealed record EditorRelease(string Version, string? DownloadUrl, long Size, DateTime PublishedUtc, string SourceUrl,
    string? HubUrl = null, long HubSize = 0, bool Prerelease = false, string Notes = "")
{
    /// <summary>The git tag of the release, from the address of its source code.</summary>
    public string Tag => Path.GetFileNameWithoutExtension(SourceUrl);

    public ReleaseChannel Channel => ReleaseChannels.Of(Version, Prerelease);
    public (Version, ReleaseChannel, int) Order => ReleaseChannels.Order(Version, Channel);
}

/// <summary>Lists the editor releases and installs one into the Hub's Editors folder.</summary>
public sealed class Releases(HubPaths paths)
{
    internal const string Repository = "Rolbubx/Solcite-Engine";

    /// <summary>
    /// The release of a version holds the Hub only. Its editor is in a second one, tagged with this after the version's tag:
    /// that one is not a version of its own.
    /// </summary>
    internal const string HiddenSuffix = "-hidden";

    internal HttpClient Http { get; init; } = Download.Http;

    /// <summary>The waits before asking again when GitHub does not answer: one per new attempt.</summary>
    internal IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    private string ListFile => Path.Combine(paths.HubData, "releases.json");

    /// <summary>
    /// The releases GitHub lists now, also kept for <see cref="Remembered"/>. A server or network failure is tried again,
    /// after <paramref name="retrying"/> is told. A refusal (the hourly limit, for one) is not: asking again would not help.
    /// </summary>
    public async Task<List<EditorRelease>> ListAsync(Action? retrying = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                string json = await RequestListAsync();
                var releases = Parse(json, Dotnet.Platform);
                Remember(json);
                return releases;
            }
            catch (Exception e) when (attempt < RetryDelays.Count && IsPassing(e))
            {
                retrying?.Invoke();
                await Task.Delay(RetryDelays[attempt]);
            }
        }
    }

    private async Task<string> RequestListAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=100");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        // The downloads' own timeout is far too long for a list someone is waiting for
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Http.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(timeout.Token);
    }

    private static bool IsPassing(Exception e) =>
        e is TaskCanceledException or HttpRequestException { StatusCode: null or >= System.Net.HttpStatusCode.InternalServerError };

    private void Remember(string json)
    {
        try
        {
            Directory.CreateDirectory(paths.HubData);
            File.WriteAllText(ListFile + ".tmp", json);
            File.Move(ListFile + ".tmp", ListFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the list is shown all the same
    }

    /// <summary>The last list GitHub gave, and when. Null when there is none, or it cannot be read.</summary>
    public (List<EditorRelease> Releases, DateTime SavedUtc)? Remembered()
    {
        try
        {
            if (!File.Exists(ListFile)) return null;
            return (Parse(File.ReadAllText(ListFile), Dotnet.Platform), File.GetLastWriteTimeUtc(ListFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException
                                      or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>The releases, the newest version first, with their editor and Hub zips for this platform if there are any.</summary>
    public static List<EditorRelease> Parse(string json, string platform)
    {
        var releases = new List<EditorRelease>();
        using var doc = JsonDocument.Parse(json);
        var published = doc.RootElement.EnumerateArray().Where(r => !r.GetProperty("draft").GetBoolean())
            .Select(r => (Release: r, Tag: r.GetProperty("tag_name").GetString() ?? "")).ToList();
        var hidden = published.Where(p => p.Tag.EndsWith(HiddenSuffix, StringComparison.OrdinalIgnoreCase))
            .ToLookup(p => p.Tag[..^HiddenSuffix.Length], p => p.Release);
        foreach (var (release, tag) in published)
        {
            if (tag.EndsWith(HiddenSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            string version = tag.TrimStart('v');
            if (!IsSafeVersion(version)) continue;
            string? url = null, hubUrl = null;
            long size = 0, hubSize = 0;
            // Versions published before the split have everything in one release
            foreach (var asset in hidden[tag].Prepend(release).SelectMany(r => r.GetProperty("assets").EnumerateArray()))
            {
                string name = (asset.GetProperty("name").GetString() ?? "").ToLowerInvariant();
                if (name == $"solcitehub-{platform}.zip")
                {
                    hubUrl = asset.GetProperty("browser_download_url").GetString();
                    hubSize = asset.GetProperty("size").GetInt64();
                }
                else if (url == null && name.EndsWith(".zip") && name.Contains("editor") && name.Contains(platform))
                {
                    url = asset.GetProperty("browser_download_url").GetString();
                    size = asset.GetProperty("size").GetInt64();
                }
            }
            releases.Add(new EditorRelease(version, url, size, release.GetProperty("published_at").GetDateTime(),
                $"https://github.com/{Repository}/archive/refs/tags/{tag}.zip", hubUrl, hubSize,
                release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean(),
                release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : ""));
        }
        return releases.OrderByDescending(r => r.Order).ToList();
    }

    /// <summary>A version names a folder and a URL: nothing but a plain version number gets through.</summary>
    internal static bool IsSafeVersion(string version) =>
        version.Length > 0 && !version.StartsWith('.') && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');

    public async Task InstallAsync(EditorRelease release, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (release.DownloadUrl == null) throw new InvalidOperationException($"{release.Version} has no package for this system.");
        Directory.CreateDirectory(paths.Editors);
        string zip = Path.Combine(paths.Editors, $".{release.Version}.zip");
        try
        {
            await Download.FileAsync(release.DownloadUrl, zip, progress, cancel, release.Size);
            await Task.Run(() => Unpack(zip, release.Version, release.Channel), cancel);
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    /// <summary>Unpacks a package beside the installs, and only moves it into place once it is complete.</summary>
    public void Unpack(string zipPath, string version, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        string partial = Path.Combine(paths.Editors, $".{version}.partial");
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        try
        {
            Directory.CreateDirectory(partial);
            // Refuses entries that would land outside the folder
            ZipFile.ExtractToDirectory(zipPath, partial);
            Finish(partial, version, channel);
        }
        finally
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        }
    }

    /// <summary>Checks a complete editor folder and moves it into place.</summary>
    internal void Finish(string partial, string version, ReleaseChannel channel = ReleaseChannel.Stable)
    {
        string target = Path.Combine(paths.Editors, version);
        if (Directory.Exists(target)) throw new IOException($"{version} is already installed.");
        if (!EditorInstalls.IsEditorFolder(partial)) throw new InvalidDataException("The package holds no editor.");
        if (!OperatingSystem.IsWindows())
        {
            string exe = Path.Combine(partial, EditorInstalls.ExecutableName);
            File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        File.WriteAllText(Path.Combine(partial, "installed-version.txt"), "v" + version);
        // A version number alone does not say that it is a beta: kept for when the releases cannot be read
        string note = Path.Combine(partial, EditorInstalls.ChannelFile);
        if (channel != ReleaseChannel.Stable) File.WriteAllText(note, channel.ToString());
        else File.Delete(note);
        Directory.Move(partial, target);
    }
}
