using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using SolciteEngine.Editor;
using Xunit;

namespace SolciteEngine.Tests;

[Trait("Category", "Critical")]
public sealed class McpServerTests : IDisposable
{
    private const string Token = "0123456789abcdef";
    private const string Ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";

    private readonly McpServer _server;
    private readonly HttpClient _client = new();

    public McpServerTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _server = new McpServer(new[] { new McpTool("noop", "", new JsonObject(), _ => "ran") }, port, Token);
        _server.Start();
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    private async Task<HttpStatusCode> Post(string body = Ping, string? token = Token, string type = "application/json",
        string? origin = null, string? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/mcp")
        {
            Content = new StringContent(body, Encoding.UTF8, type),
        };
        if (token != null) request.Headers.Add("Authorization", "Bearer " + token);
        if (origin != null) request.Headers.Add("Origin", origin);
        if (host != null) request.Headers.Host = host;
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task ServesAClientWithTheToken() => Assert.Equal(HttpStatusCode.OK, await Post());

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task RefusesAMissingOrWrongToken(string? token) => Assert.Equal(HttpStatusCode.Unauthorized, await Post(token: token));

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("null")]
    public async Task RefusesWebPages(string origin) => Assert.Equal(HttpStatusCode.Forbidden, await Post(origin: origin));

    [Fact]
    public async Task RefusesAnotherHostName()
    {
        // Refused by our check (403) or already by the listener, which only knows its own names
        var status = await Post(host: $"evil.example:{_server.Port}");
        Assert.True((int)status >= 400, $"served: {status}");
    }

    [Fact]
    public async Task RefusesOtherContentTypes() => Assert.Equal(HttpStatusCode.UnsupportedMediaType, await Post(type: "text/plain"));

    [Fact]
    public async Task RefusesAHugeBody() =>
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Post(new string(' ', McpServer.MaxBodyBytes + 1)));

    [Fact]
    public void KeepsTheTokenForTheUserOnly()
    {
        string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        string path = Path.Combine(folder, "mcp-token");
        try
        {
            string token = McpToken.LoadOrCreate(path);
            Assert.Equal(64, token.Length);
            Assert.Equal(token, McpToken.LoadOrCreate(path));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
