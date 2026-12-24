using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SolciteEngine.Core;
using SolciteEngine.Editor;
using SolciteEngine.Scripting;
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

public sealed class SimulatedInputTests
{
    [Fact]
    public void AHeldKeyIsPressedOnceThenReleasedByItself()
    {
        var input = new SimulatedInput();
        input.Hold(new InputFrame { Keys = new[] { Keys.W } }, 0.25f);

        input.Step(0.1f);
        Assert.True(input.IsDown(Keys.W) && input.WasPressed(Keys.W));
        input.Step(0.1f);
        Assert.True(input.IsDown(Keys.W) && !input.WasPressed(Keys.W));
        input.Step(0.1f);
        input.Step(0.1f);
        Assert.True(!input.IsDown(Keys.W) && input.WasReleased(Keys.W));
        input.Step(0.1f);
        Assert.False(input.WasReleased(Keys.W));
        Assert.False(input.Busy);
    }

    [Fact]
    public void ATapShorterThanAFrameStillLastsOneFrameAndIsWaitedFor()
    {
        var input = new SimulatedInput();
        bool done = false, seenReleased = false;
        input.Hold(new InputFrame { UsesGamepad = true, Buttons = new[] { GamepadButton.A }, LeftStick = new Vector2(0f, 1f) }, 0.001f);
        input.After(0.001f, () => done = true);

        input.Step(0.1f);
        Assert.True(input.Gamepad!.WasPressed(GamepadButton.A));
        Assert.True(input.Gamepad.LeftStick.Y > 0.9f);
        while (!done && input.Busy)
        {
            input.Step(0.1f);
            seenReleased |= input.Gamepad?.WasReleased(GamepadButton.A) == true;
        }
        Assert.True(done && seenReleased);
    }

    [Fact]
    public void TheMouseMovesByTheAskedAmountAndScrollsOnce()
    {
        var input = new SimulatedInput();
        input.Hold(new InputFrame { MouseMove = new Vector2(100f, 0f), Scroll = 1f }, 0.25f);
        float moved = 0f, scrolled = 0f;
        for (int i = 0; i < 6; i++)
        {
            input.Step(0.1f);
            moved += input.MouseDelta.X;
            scrolled += input.Scroll;
        }
        Assert.Equal(100f, moved, 3);
        Assert.Equal(1f, scrolled);
    }
}
