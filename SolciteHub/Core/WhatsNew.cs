using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SolciteHub.Core;

/// <summary>
/// What the Hub's banner shows, from <c>Hub-What-New.md</c>. <paramref name="Id"/> changes with the file, so that a banner
/// closed by the user comes back with the next news.
/// </summary>
public sealed record News(string Id, string Title, IReadOnlyList<string> Lines, Uri? Picture, string? LinkText, Uri? Link);

/// <summary>Reads <c>Hub-What-New.md</c> on the latest version of the main branch: the news change without a new release.</summary>
public static partial class WhatsNew
{
    public static readonly Uri Source = new("https://raw.githubusercontent.com/Rolbubx/Solcite-Engine/main/Hub-What-New.md");

    private const int MaxLines = 3;
    private const int MaxText = 64 * 1024, MaxPicture = 8 * 1024 * 1024;

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"!\[[^\]]*\]\(\s*([^)\s]+)[^)]*\)")]
    private static partial Regex Images();

    [GeneratedRegex(@"\[([^\]]+)\]\(\s*([^)\s]+)[^)]*\)")]
    private static partial Regex Links();

    /// <summary>
    /// The first heading is the title, the first picture the banner's background and the first link its button. The other
    /// lines are the text. Null when there is no heading: there is nothing to announce.
    /// </summary>
    public static News? Parse(string markdown, Uri source)
    {
        string text = Comments().Replace(markdown, "");
        Uri? picture = null, link = null;
        if (Images().Match(text) is { Success: true } image) picture = Resolve(source, image.Groups[1].Value);
        text = Images().Replace(text, "");
        string? title = null, linkText = null;
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (Links().Match(line) is { Success: true } found && link == null && Resolve(source, found.Groups[2].Value) is { } url)
            {
                (link, linkText) = (url, Plain(found.Groups[1].Value));
                if (found.Value == line) continue;   // a line of its own is only the button
            }
            line = Links().Replace(line, "$1");
            if (line.StartsWith('#'))
            {
                title ??= Plain(line.TrimStart('#'));
                continue;
            }
            if (line.StartsWith("- ") || line.StartsWith("* ")) line = "•  " + line[2..];
            line = Plain(line);
            if (line.Length > 0 && lines.Count < MaxLines) lines.Add(line);
        }
        if (string.IsNullOrEmpty(title)) return null;
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(markdown.ReplaceLineEndings("\n"))));
        return new News(id, title, lines, picture, linkText, link);
    }

    private static string Plain(string line) => line.Replace("**", "").Replace("`", "").Trim();

    /// <summary>A path is relative to the file. Only https gets through: a link opens in the browser.</summary>
    private static Uri? Resolve(Uri source, string target) =>
        Uri.TryCreate(source, target, out var url) && url.Scheme == Uri.UriSchemeHttps ? url : null;

    public static async Task<News?> FetchAsync(CancellationToken cancel = default) =>
        Parse(Encoding.UTF8.GetString(await GetAsync(Source, MaxText, cancel)).TrimStart('\uFEFF'), Source);

    public static Task<byte[]> FetchPictureAsync(Uri picture, CancellationToken cancel = default) => GetAsync(picture, MaxPicture, cancel);

    private static async Task<byte[]> GetAsync(Uri url, int longest, CancellationToken cancel)
    {
        using var response = await Download.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, cancel)) > 0)
        {
            if (output.Length + read > longest) throw new InvalidDataException($"{url} is too big.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
