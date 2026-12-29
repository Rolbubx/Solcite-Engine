using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SolciteEngine.Editor;

/// <summary>
/// Packages that live in a public GitHub repository: a <c>package.json</c> at its root, and the package's files (what
/// unzipping an exported package gives). The repository's own licence is the package's, as GitHub reads it.
/// </summary>
public static class GitHubPackages
{
    /// <summary>The most a download may weigh.</summary>
    private const long MaxDownload = 256L * 1024 * 1024;

    private static readonly HttpClient Shared = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SolciteEngine");   // GitHub's API refuses requests without one
        return http;
    }

    /// <summary>What a repository says it is, or why it cannot be had.</summary>
    public sealed record Listing(PackageInfo? Package, string Problem = "");

    /// <summary><c>owner/name</c> from what was typed or pasted: that, a github.com address or a <c>solcite://</c> link.</summary>
    public static string? ParseRepo(string text)
    {
        text = text.Trim();
        var match = Regex.Match(text, @"\A(?:(?:https?://)?(?:www\.)?github\.com/|solcite://add/?\?repo=)?(?<repo>[^/?#]+/[^/?#]+?)(?:\.git)?/?(?:[?#].*)?\z",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        string repo = Uri.UnescapeDataString(match.Groups["repo"].Value);
        return PackageRules.IsRepo(repo) && !repo.StartsWith(PackageRules.LocalOwner, StringComparison.OrdinalIgnoreCase) ? repo : null;
    }

    /// <summary>Reads the <c>package.json</c> of the repository, without downloading the package.</summary>
    public static async Task<Listing> Look(string repo, HttpClient? http = null, CancellationToken ct = default)
    {
        http ??= Shared;
        try
        {
            using var response = await http.GetAsync($"https://raw.githubusercontent.com/{repo}/HEAD/{PackageImporter.MetaFile}", ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new Listing(null, $"github.com/{repo} is not a package: it has no package.json, does not exist or is private.");
            response.EnsureSuccessStatusCode();
            var meta = Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (meta == null) return new Listing(null, $"The package.json of github.com/{repo} cannot be read.");
            var (licence, description) = await About(repo, http, ct).ConfigureAwait(false);
            return new Listing(Describe(repo, meta, licence, description, Array.Empty<PackageFile>()));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return new Listing(null, $"GitHub did not answer: {e.Message}");
        }
    }

    /// <summary>Downloads the repository's default branch. Nothing is written in the project.</summary>
    public static async Task<Listing> Download(string repo, HttpClient? http = null, CancellationToken ct = default)
    {
        http ??= Shared;
        string file = Path.Combine(Path.GetTempPath(), $"solcite-package-{Guid.NewGuid():N}.zip");
        try
        {
            var (licence, description) = await About(repo, http, ct).ConfigureAwait(false);
            using (var response = await http.GetAsync($"https://codeload.github.com/{repo}/zip/HEAD", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = File.Create(file);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if ((done += read) > MaxDownload) return new Listing(null, $"github.com/{repo} is too big to be a package.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }

            using var zip = ZipFile.OpenRead(file);
            // GitHub puts everything in one folder, named after the repository and the version
            string top = zip.Entries.FirstOrDefault()?.FullName.Split('/')[0] + "/";
            var (meta, files, _, tooBig) = PackageImporter.ReadEntries(zip, top);
            if (tooBig) return new Listing(null, $"github.com/{repo} is too big to be a package.");
            if (meta == null) return new Listing(null, $"github.com/{repo} is not a package: it has no package.json that can be read.");
            return new Listing(Describe(repo, meta, licence, description, files));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new Listing(null, $"github.com/{repo} could not be downloaded: {e.Message}");
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    private static PackageImporter.Meta? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<PackageImporter.Meta>(json.TrimStart('\uFEFF'), PackageImporter.Pretty); }
        catch (JsonException) { return null; }
    }

    /// <summary>The licence GitHub found and the description. Empty when its API does not answer (it limits how often).</summary>
    private static async Task<(string Licence, string Description)> About(string repo, HttpClient http, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"https://api.github.com/repos/{repo}", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return ("", "");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            string licence = root.TryGetProperty("license", out var l) && l.ValueKind == JsonValueKind.Object
                             && l.TryGetProperty("spdx_id", out var id) ? id.GetString() ?? "" : "";
            string description = root.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";
            return (licence == "NOASSERTION" ? "" : licence, description);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return ("", ""); }
    }

    private static PackageInfo Describe(string repo, PackageImporter.Meta meta, string licence, string description, IReadOnlyList<PackageFile> files) => new()
    {
        Repo = repo,
        Name = meta.Name is { Length: > 0 } name ? name : PackageRules.FolderOf(repo),
        Author = meta.Author is { Length: > 0 } author ? author : repo[..repo.IndexOf('/')],
        Version = meta.Version ?? "",
        Description = meta.Description is { Length: > 0 } own ? own : description,
        // What GitHub reads in the licence file wins over what package.json claims
        License = licence.Length > 0 ? licence : meta.License ?? "",
        ArtLicense = meta.ArtLicense ?? "",
        Root = meta.Root ?? "",
        Files = files,
    };
}
