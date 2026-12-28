using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SolciteHub.Core;

/// <summary>What is new in a version: the lines shown, and how many more there are.</summary>
public sealed record ReleaseNews(IReadOnlyList<string> Lines, int More);

/// <summary>What the window of a version says about it, read from GitHub at the tag of that version.</summary>
public static partial class ReleaseDetails
{
    private const int MaxLines = 5;

    public static string LicenseUrl(EditorRelease release, string file = "LICENSE") =>
        $"https://github.com/{Releases.Repository}/blob/{release.Tag}/{file}";

    private static string Raw(EditorRelease release, string file) =>
        $"https://raw.githubusercontent.com/{Releases.Repository}/{release.Tag}/{file}";

    public static Task<string> LicenseAsync(EditorRelease release, CancellationToken cancel = default) =>
        Download.Http.GetStringAsync(Raw(release, "LICENSE"), cancel);

    public static async Task<int> DotnetAsync(EditorRelease release, CancellationToken cancel = default) =>
        SourceBuilder.SdkIn(await Download.Http.GetStringAsync(Raw(release, SourceBuilder.Project), cancel));

    /// <summary>The release before this one: what its news are compared with. A stable one follows a stable one.</summary>
    public static EditorRelease? Previous(EditorRelease release, IEnumerable<EditorRelease> releases) =>
        releases.Where(r => r.Order.CompareTo(release.Order) < 0
                            && (release.Channel != ReleaseChannel.Stable || r.Channel == ReleaseChannel.Stable))
            .MaxBy(r => r.Order);

    // ---- what's new -----------------------------------------------------------------------------

    [GeneratedRegex(@"/compare/([A-Za-z0-9.\-]+)\.\.\.([A-Za-z0-9.\-]+)")]
    private static partial Regex Compared();

    [GeneratedRegex(@"\s+by @\S+ in https://\S+$")]
    private static partial Regex Credit();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex Links();

    /// <summary>The list items of release notes. GitHub's own notes may hold none, only a link to the changes.</summary>
    public static List<string> Items(string notes) => notes.Split('\n')
        .Select(line => line.Trim())
        .Where(line => line.StartsWith("- ") || line.StartsWith("* "))
        .Select(line => Links().Replace(Credit().Replace(line[2..], ""), "$1").Replace("**", "").Replace("`", "").Trim())
        .Where(line => line.Length > 0)
        .ToList();

    /// <summary>The titles of the commits in GitHub's comparison, the newest first, without the merges.</summary>
    public static List<string> Commits(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("commits").EnumerateArray()
            .Where(c => !c.TryGetProperty("parents", out var parents) || parents.GetArrayLength() < 2)
            .Select(c => (c.GetProperty("commit").GetProperty("message").GetString() ?? "").Split('\n')[0].Trim())
            .Where(title => title.Length > 0)
            .Reverse()
            .ToList();
    }

    public static ReleaseNews Short(IReadOnlyList<string> lines) => new(lines.Take(MaxLines).ToList(), Math.Max(0, lines.Count - MaxLines));

    /// <summary>The release notes, or else the changes since the previous version.</summary>
    public static async Task<ReleaseNews> NewsAsync(EditorRelease release, EditorRelease? previous, CancellationToken cancel = default)
    {
        var items = Items(release.Notes);
        if (items.Count > 0) return Short(items);
        string? from = previous?.Tag, to = release.Tag;
        if (Compared().Match(release.Notes) is { Success: true } range) (from, to) = (range.Groups[1].Value, range.Groups[2].Value);
        if (from == null) return Short([]);
        return Short(Commits(await ApiAsync($"compare/{from}...{to}", cancel)));
    }

    // ---- sizes ----------------------------------------------------------------------------------

    /// <summary>What the editor package takes once unpacked, read from the list of files at the end of the zip.</summary>
    public static Task<long> InstalledSizeAsync(EditorRelease release, CancellationToken cancel = default) => Task.Run(() =>
    {
        using var stream = new RemoteFile(release.DownloadUrl!, release.Size, cancel);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        return zip.Entries.Sum(e => e.Length);
    }, cancel);

    /// <summary>What the source code takes once unpacked (the files <see cref="SourceBuilder.UnpackSource"/> keeps).</summary>
    public static long SourceSize(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.GetProperty("truncated").GetBoolean()) throw new InvalidDataException("GitHub did not list every file.");
        long size = 0;
        foreach (var file in doc.RootElement.GetProperty("tree").EnumerateArray())
        {
            string path = file.GetProperty("path").GetString() ?? "";
            if (file.GetProperty("type").GetString() == "blob" && (!path.Contains('/') || path.StartsWith("SolciteEngine/")))
                size += file.GetProperty("size").GetInt64();
        }
        return size;
    }

    public static async Task<long> SourceSizeAsync(EditorRelease release, CancellationToken cancel = default) =>
        SourceSize(await ApiAsync($"git/trees/{release.Tag}?recursive=1", cancel));

    private static async Task<string> ApiAsync(string path, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Releases.Repository}/{path}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Download.Http.SendAsync(request, cancel);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancel);
    }
}
