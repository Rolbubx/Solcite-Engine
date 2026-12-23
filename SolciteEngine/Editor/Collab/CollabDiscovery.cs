using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SolciteEngine.Editor.Collab;

/// <summary>
/// Finds a host on the local network from its session ID alone, so a guest needs no IP address. The host listens on a
/// UDP port and answers "who has session X?" with its TCP port, but only for its own ID (the ID is the question's
/// content: a stranger who does not know it learns nothing). Across the internet or a VPN without broadcast, the guest
/// gives the host's address instead.
/// </summary>
public sealed class CollabDiscovery : IDisposable
{
    public const int DefaultPort = 8778;
    private const string Ask = "SOLCITE?";
    private const string Answer = "SOLCITE!";

    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Answers for <paramref name="sessionId"/> with <paramref name="tcpPort"/>. Null if the port is taken or the network refuses.</summary>
    public static CollabDiscovery? StartResponder(string sessionId, int tcpPort, int port = DefaultPort)
    {
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);   // two editors on one machine
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            var responder = new CollabDiscovery(udp);
            _ = Task.Run(() => responder.Loop(sessionId.Trim().ToUpperInvariant(), tcpPort));
            return responder;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private CollabDiscovery(UdpClient udp) => _udp = udp;

    private async Task Loop(string sessionId, int tcpPort)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var received = await _udp.ReceiveAsync(_stop.Token);
                string text = Encoding.UTF8.GetString(received.Buffer);
                if (text.StartsWith(Ask, StringComparison.Ordinal) && text[Ask.Length..].Trim().ToUpperInvariant() == sessionId)
                    await _udp.SendAsync(Encoding.UTF8.GetBytes(Answer + tcpPort), received.RemoteEndPoint, _stop.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { /* a bad datagram or an ICMP error: keep listening */ }
        }
    }

    /// <summary>Asks the network (and this machine) who hosts <paramref name="sessionId"/>; null if nobody answers in time.</summary>
    public static async Task<(IPAddress address, int port)?> FindAsync(string sessionId, int timeoutMs = 3000, int port = DefaultPort)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        var question = Encoding.UTF8.GetBytes(Ask + sessionId.Trim().ToUpperInvariant());
        using var timeout = new CancellationTokenSource(timeoutMs);

        foreach (var target in new[] { IPAddress.Loopback, IPAddress.Broadcast })
        {
            try { await udp.SendAsync(question, new IPEndPoint(target, port), timeout.Token); }
            catch (SocketException) { /* no route for this one */ }
        }

        try
        {
            while (true)
            {
                var reply = await udp.ReceiveAsync(timeout.Token);
                string text = Encoding.UTF8.GetString(reply.Buffer);
                if (text.StartsWith(Answer, StringComparison.Ordinal) && int.TryParse(text[Answer.Length..], out int tcpPort) && tcpPort is > 0 and < 65536)
                    return (reply.RemoteEndPoint.Address, tcpPort);
            }
        }
        catch (OperationCanceledException) { return null; }
        catch (SocketException) { return null; }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _udp.Dispose();
    }
}
