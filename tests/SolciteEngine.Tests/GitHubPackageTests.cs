using System.IO.Compression;
using System.Net;
using System.Text;
using SolciteEngine.Editor;

namespace SolciteEngine.Tests;

public class GitHubPackageTests
{
    /// <summary>A GitHub that knows one repository, "owner/spin".</summary>
    private sealed class FakeGitHub(string licence = "MIT", bool package = true) : HttpMessageHandler
    {
        private const string Json = """{ "version": "1.2", "license": "MIT" }""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            HttpContent? content = request.RequestUri!.ToString() switch
            {
                "https://raw.githubusercontent.com/owner/spin/HEAD/package.json" when package => new StringContent(Json),
                "https://api.github.com/repos/owner/spin" => new StringContent($$"""{ "description": "Spins.", "license": { "spdx_id": "{{licence}}" } }"""),
                "https://codeload.github.com/owner/spin/zip/HEAD" => new ByteArrayContent(Zip()),
                _ => null,
            };
            return Task.FromResult(new HttpResponseMessage(content == null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = content });
        }

        private byte[] Zip()
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (path, text) in new[] { ("spin-abc/package.json", Json), ("spin-abc/Scripts/Spin.cs", "class Spin { }"), ("spin-abc/.github/x.yml", "x") })
                {
                    if (!package && path.EndsWith("package.json")) continue;
                    using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                    writer.Write(text);
                }
            return memory.ToArray();
        }
    }

    [Theory]
    [InlineData("owner/spin", "owner/spin")]
    [InlineData(" https://github.com/owner/spin.git ", "owner/spin")]
    [InlineData("github.com/owner/spin/", "owner/spin")]
    [InlineData("solcite://add?repo=owner/spin", "owner/spin")]
    [InlineData("https://example.com/owner/spin", null)]
    [InlineData("owner", null)]
    [InlineData("local/spin", null)]
    public void ParseRepo(string text, string? repo) => Assert.Equal(repo, GitHubPackages.ParseRepo(text));

    [Fact]
    public async Task LookThenDownload()
    {
        using var http = new HttpClient(new FakeGitHub());
        var look = await GitHubPackages.Look("owner/spin", http);
        Assert.Equal(("spin", "1.2", "MIT", "Spins."), (look.Package!.Name, look.Package.Version, look.Package.License, look.Package.Description));
        Assert.Empty(look.Package.Files);

        var download = await GitHubPackages.Download("owner/spin", http);
        Assert.Equal("Scripts/Spin.cs", Assert.Single(download.Package!.Files).Path);
        Assert.Null(PackageRules.WhyRefused(download.Package));
        Assert.False(download.Package.Local);
    }

    [Fact]
    public async Task TheRepositorysLicenceWinsOverWhatPackageJsonClaims()
    {
        using var http = new HttpClient(new FakeGitHub(licence: "GPL-3.0"));
        var download = await GitHubPackages.Download("owner/spin", http);
        Assert.Contains("GPL-3.0", PackageRules.WhyRefused(download.Package!));
    }

    [Fact]
    public async Task ARepositoryWithoutPackageJsonIsNotAPackage()
    {
        using var http = new HttpClient(new FakeGitHub(package: false));
        Assert.Null((await GitHubPackages.Look("owner/spin", http)).Package);
        var download = await GitHubPackages.Download("owner/spin", http);
        Assert.Null(download.Package);
        Assert.Contains("package.json", download.Problem);
    }

    [Fact]
    public void TheListIsWrittenAndRead()
    {
        string folder = Path.Combine(Path.GetTempPath(), "solcite-list-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "my-packages.json");
        try
        {
            MyPackages.Add("a/one", file);
            MyPackages.Add("A/One", file);
            MyPackages.Add("b/two", file);
            Assert.Equal(2, MyPackages.Load(file).Count);
            MyPackages.Remove("a/one", file);
            Assert.Equal(new[] { "b/two" }, MyPackages.Load(file));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
