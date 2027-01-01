using System.Net;
using System.Net.Sockets;
using SolciteEngine.Editor.Collab;
using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class JoinSessionTests
{
    private static JoinSession Read(string id, string passkey, string address)
    {
        Assert.Null(JoinSession.Parse(id, passkey, address, out var session));
        return session!;
    }

    [Theory]
    [InlineData("", "auto")]
    [InlineData(" 203.0.113.5 ", "203.0.113.5:8777")]
    [InlineData("10.8.0.2:9000", "10.8.0.2:9000")]
    [InlineData("my-pc.local", "my-pc.local:8777")]
    public void GivesTheEditorWhatItNeeds(string address, string host) =>
        Assert.Equal(new[] { "--collab-join", host, "K7QM-Ana-Lou", "0042" }, Read(" K7QM-Ana Lou ", "0042", address).Arguments);

    [Theory]
    [InlineData("", "1234", "")]
    [InlineData("--sandbox", "1234", "")]
    [InlineData("AB/../CD", "1234", "")]
    [InlineData("K7QM-Ana", "123", "")]
    [InlineData("K7QM-Ana", "12a4", "")]
    [InlineData("K7QM-Ana", "1234", "--game")]
    [InlineData("K7QM-Ana", "1234", "two words")]
    [InlineData("K7QM-Ana", "1234", "10.0.0.1:0")]
    [InlineData("K7QM-Ana", "1234", "10.0.0.1:port")]
    [InlineData("K7QM-Ana", "1234", ":8777")]
    [InlineData("K7QM-Ana", "1234", "fe80::1")]
    public void RefusesWhatCannotWork(string id, string passkey, string address)
    {
        Assert.NotNull(JoinSession.Parse(id, passkey, address, out var session));
        Assert.Null(session);
    }

    [Fact]
    public async Task SaysWhetherAHostAnswersAtTheAddress()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var session = Read("K7QM-Ana", "1234", $"127.0.0.1:{port}");
        Assert.Null((await session.ReachAsync()).Error);

        listener.Stop();
        Assert.Contains($"127.0.0.1:{port}", (await session.ReachAsync()).Error);
    }

    [Fact]
    public async Task FindsTheHostByItsIdAlone()
    {
        int port;
        using (var free = new UdpClient(new IPEndPoint(IPAddress.Any, 0))) port = ((IPEndPoint)free.Client.LocalEndPoint!).Port;
        using var host = CollabDiscovery.StartResponder("K7QM-Ana", 9123, port);
        Assert.NotNull(host);

        var (error, found) = await Read("k7qm-ana", "1234", "").ReachAsync(discoveryPort: port);
        Assert.Null(error);
        Assert.Equal(9123, found.Port);
        Assert.NotNull(found.Host);

        Assert.NotNull((await Read("OTHER-ID", "1234", "").ReachAsync(timeoutMs: 400, discoveryPort: port)).Error);
    }

    [Fact]
    public void JoiningAgainFindsTheProjectOfTheFirstTime()
    {
        string location = Path.Combine(Path.GetTempPath(), "solcite-join-" + Guid.NewGuid().ToString("N"));
        var session = Read("K7QM-Ana", "1234", "");
        Assert.Null(ProjectLibrary.CheckNewProject(location, session.ProjectName));
        try
        {
            // Where the editor creates it: the check for a new project finds it taken
            Directory.CreateDirectory(session.ProjectFolder(location));
            File.WriteAllText(Path.Combine(session.ProjectFolder(location), "infos.json"), "{}");
            Assert.NotNull(ProjectLibrary.CheckNewProject(location, session.ProjectName));
            Assert.True(ProjectLibrary.IsProjectFolder(session.ProjectFolder(location)));
        }
        finally { Directory.Delete(location, recursive: true); }
    }

    [Fact]
    public async Task CancelStopsTheWait()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read("K7QM-Ana", "1234", "127.0.0.1:9").ReachAsync(cancel.Token));
    }
}
