using System.Net;
using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class ReleaseListTests : IDisposable
{
    private const string List = """[{"tag_name":"v0.1.0.9","draft":false,"published_at":"2026-01-01T00:00:00Z","assets":[]}]""";

    private readonly string _root = Directory.CreateTempSubdirectory("solcite-list-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Answers each request with the next status, then keeps to the last one.</summary>
    private sealed class GitHub(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var status = answers[Math.Min(Requests++, answers.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(List) });
        }
    }

    private Releases Releases(GitHub github) =>
        new(new HubPaths(_root)) { Http = new HttpClient(github), RetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };

    [Fact]
    public void TakesTheEditorFromTheHiddenReleaseOfAVersion()
    {
        static string Release(string tag, bool pre, string asset) =>
            $$"""{"tag_name":"{{tag}}","draft":false,"prerelease":{{(pre ? "true" : "false")}},"published_at":"2026-01-01T00:00:00Z","assets":[{"name":"{{asset}}","size":1,"browser_download_url":"https://x/{{tag}}/{{asset}}"}]}""";
        string json = $"[{Release("v0.2.0-hidden", true, "SolciteEngine-Editor-linux-x64.zip")},{Release("v0.2.0", false, "SolciteHub-linux-x64.zip")}]";

        var release = Assert.Single(Core.Releases.Parse(json, "linux-x64"));
        Assert.Equal(("0.2.0", ReleaseChannel.Stable), (release.Version, release.Channel));
        Assert.Equal("https://x/v0.2.0-hidden/SolciteEngine-Editor-linux-x64.zip", release.DownloadUrl);
        Assert.Equal("https://x/v0.2.0/SolciteHub-linux-x64.zip", release.HubUrl);
    }

    [Fact]
    public async Task AsksAgainWhenGitHubIsUnavailable()
    {
        var github = new GitHub(HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway, HttpStatusCode.OK);
        int retries = 0;
        var list = await Releases(github).ListAsync(() => retries++);
        Assert.Equal("0.1.0.9", Assert.Single(list).Version);
        Assert.Equal((3, 2), (github.Requests, retries));
    }

    [Fact]
    public async Task KeepsTheLastListWhenGitHubStaysDown()
    {
        await Releases(new GitHub(HttpStatusCode.OK)).ListAsync();
        var down = new GitHub(HttpStatusCode.ServiceUnavailable);
        var releases = Releases(down);
        await Assert.ThrowsAsync<HttpRequestException>(() => releases.ListAsync());
        Assert.Equal(3, down.Requests);
        Assert.Equal("0.1.0.9", Assert.Single(releases.Remembered()!.Value.Releases).Version);
    }

    [Fact]
    public async Task DoesNotAskAgainWhenGitHubRefuses()
    {
        var github = new GitHub(HttpStatusCode.Forbidden);
        var releases = Releases(github);
        await Assert.ThrowsAsync<HttpRequestException>(() => releases.ListAsync());
        Assert.Equal(1, github.Requests);
        Assert.Null(releases.Remembered());
    }
}
