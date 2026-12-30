using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace SolciteEngine.Editor.Collab;

/// <summary>What the network thread tells the editor.</summary>
public enum NetEventKind
{
    /// <summary>A message arrived (on the host: from an authenticated guest, <see cref="NetItem.From"/> is its id).</summary>
    Message,

    /// <summary>Host: a guest left. Guest: the connection to the host ended (<see cref="NetItem.Reason"/> says why).</summary>
    Closed,
}

public readonly record struct NetItem(NetEventKind Kind, int From, JsonObject? Body, string? Reason);

/// <summary>
/// The wire of a collaboration session: newline-delimited JSON over TCP. One host (peer 0) and its guests; the host
/// relays. A guest must open with a <c>hello</c> carrying the session code, otherwise the host answers <c>reject</c> and
/// hangs up. Everything is read and written on background threads; the editor drains <see cref="TryDequeue"/> from its
/// own thread, so the scene is never touched from here.
/// The traffic is encrypted with TLS. The host makes a new self-signed certificate for each session and the guest does
/// not check it: someone listening learns nothing, but someone able to intercept the connection and answer in the host's
/// place is not detected, so a VPN or an SSH tunnel is still the way to cross an untrusted network.
/// </summary>
public sealed class CollabNet : IDisposable
{
    public const int DefaultPort = 8777;
    public const int Protocol = 1;
    public const int MaxGuests = 8;
    private const int MaxLine = 32 * 1024 * 1024;

    private sealed class Peer
    {
        public int Id;
        public TcpClient Client = null!;
        public SslStream Stream = null!;   // set once the TLS handshake is done
        public readonly Channel<byte[]> Out = Channel.CreateUnbounded<byte[]>();
        public volatile bool Authed;
        public volatile bool Rejected;   // wrong code: a "reject" is being flushed, then the connection closes
    }

    private readonly ConcurrentQueue<NetItem> _incoming = new();
    private readonly ConcurrentDictionary<int, Peer> _peers = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _code;
    private TcpListener? _listener;
    private X509Certificate2? _certificate;   // host only
    private int _nextId;
    private volatile string _status = "";
    private volatile bool _disposed;

    private CollabNet(bool isHost, string code)
    {
        IsHost = isHost;
        _code = code;
    }

    public bool IsHost { get; }

    /// <summary>Host: the port it listens on. Guest: the port it connects to.</summary>
    public int Port { get; private set; }

    /// <summary>"Connecting...", "Connected", an error... (guests only).</summary>
    public string Status => _status;

    /// <summary>Guest: the host accepted the connection (a hello went out).</summary>
    public bool IsConnected => !IsHost && _peers.ContainsKey(0) && _status == "Connected";

    public int GuestCount => _peers.Values.Count(p => p.Authed);

    public bool TryDequeue(out NetItem item) => _incoming.TryDequeue(out item);

    // ---- start ------------------------------------------------------------------------------------

    /// <summary>Listens on every interface (so the others on the network can reach it). Port 0 picks a free one.</summary>
    public static CollabNet StartHost(int port, string code)
    {
        var net = new CollabNet(true, code) { _certificate = NewCertificate() };
        net._listener = new TcpListener(IPAddress.Any, port);
        net._listener.Start();
        net.Port = ((IPEndPoint)net._listener.LocalEndpoint).Port;
        _ = Task.Run(net.AcceptLoop);
        return net;
    }

    /// <summary>Connects in the background and says hello; watch <see cref="Status"/> and the incoming messages.</summary>
    public static CollabNet Join(string host, int port, string code, string name)
    {
        var net = new CollabNet(false, code) { Port = port, _status = "Connecting..." };
        _ = Task.Run(() => net.ConnectLoop(host, port, name));
        return net;
    }

    // ---- sending ----------------------------------------------------------------------------------

    /// <summary>Guest: to the host (use peer 0). Host: to one guest.</summary>
    public void Send(int peer, JsonObject body)
    {
        if (_peers.TryGetValue(peer, out var p)) p.Out.Writer.TryWrite(Encode(body));
    }

    /// <summary>Host: to every authenticated guest except <paramref name="except"/>. Guest: to the host.</summary>
    public void Broadcast(JsonObject body, int except = -1)
    {
        var bytes = Encode(body);
        foreach (var p in _peers.Values)
            if (p.Id != except && (!IsHost || p.Authed)) p.Out.Writer.TryWrite(bytes);
    }

    private static byte[] Encode(JsonObject body) => Encoding.UTF8.GetBytes(body.ToJsonString() + "\n");

    // ---- connections ------------------------------------------------------------------------------

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; }

            client.NoDelay = true;
            if (_peers.Count >= MaxGuests) { client.Close(); continue; }
            var peer = new Peer { Id = Interlocked.Increment(ref _nextId), Client = client };
            _peers[peer.Id] = peer;
            _ = Task.Run(() => RunPeer(peer));
            // A connection that never says hello does not keep a slot.
            _ = Task.Delay(10_000).ContinueWith(_ => { if (!peer.Authed) Drop(peer); });
        }
    }

    private async Task ConnectLoop(string host, int port, string name)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(8000);
            await client.ConnectAsync(host, port, timeout.Token);
        }
        catch (Exception e)
        {
            client.Close();
            _status = $"Could not connect: {(e is OperationCanceledException ? "timed out" : e.Message)}";
            _incoming.Enqueue(new NetItem(NetEventKind.Closed, 0, null, _status));
            return;
        }

        var peer = new Peer { Id = 0, Client = client, Authed = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(8000);
            peer.Stream = new SslStream(client.GetStream());
            await peer.Stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "solcite-collab",
                // Self-signed and new at each session: there is nothing to check it against (see the class summary).
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }, timeout.Token);
        }
        catch (Exception)
        {
            client.Close();
            _status = "Could not connect: no encrypted connection (is the host on the same version of Solcite?)";
            _incoming.Enqueue(new NetItem(NetEventKind.Closed, 0, null, _status));
            return;
        }

        _peers[0] = peer;
        _status = "Connected";
        Send(0, new JsonObject { ["t"] = "hello", ["code"] = _code, ["name"] = name, ["v"] = Protocol });
        await RunPeer(peer);
    }

    private async Task RunPeer(Peer peer)
    {
        string reason = "Disconnected.";
        try
        {
            if (IsHost)
            {
                // A handshake that stalls is cut by the same 10 s limit as a missing hello.
                peer.Stream = new SslStream(peer.Client.GetStream());
                await peer.Stream.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
            }
            _ = Task.Run(() => WriteLoop(peer));
            var stream = peer.Stream;
            var buffer = new byte[64 * 1024];
            var line = new MemoryStream();
            bool open = true;
            while (open && !_stop.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buffer, _stop.Token);
                if (n == 0) break;

                int start = 0;
                for (int i = 0; i < n && open; i++)
                {
                    if (buffer[i] != (byte)'\n') continue;
                    line.Write(buffer, start, i - start);
                    start = i + 1;
                    open = Handle(peer, line.ToArray());
                    line.SetLength(0);
                }
                if (!open) break;

                line.Write(buffer, start, n - start);
                if (line.Length > MaxLine)
                {
                    reason = "Message too large.";
                    break;
                }
            }
        }
        catch (Exception) when (!_stop.IsCancellationRequested)
        {
            // the connection broke: reported below
        }
        catch (OperationCanceledException)
        {
        }

        bool wasAuthed = peer.Authed;
        if (peer.Rejected)
        {
            // Let the write loop flush the "reject" and close the socket itself; closing it here would cut the message off.
            _peers.TryRemove(peer.Id, out _);
            return;
        }
        Drop(peer);
        if (_disposed) return;
        if (!IsHost)
        {
            if (_status == "Connected") _status = reason;
            _incoming.Enqueue(new NetItem(NetEventKind.Closed, 0, null, _status));
        }
        else if (wasAuthed) _incoming.Enqueue(new NetItem(NetEventKind.Closed, peer.Id, null, reason));
    }

    /// <summary>One line from a peer. False = hang up on it.</summary>
    private bool Handle(Peer peer, byte[] line)
    {
        JsonObject? body;
        try { body = JsonNode.Parse(line) as JsonObject; }
        catch (Exception) { return true; }   // garbage: ignored
        if (body == null) return true;

        if (IsHost && !peer.Authed)
        {
            string? code = body["code"]?.GetValue<string>();
            long now = Environment.TickCount64;
            bool locked = now < _lockedUntil;
            bool ok = !locked && body["t"]?.GetValue<string>() == "hello" && code != null && CodesMatch(code, _code);
            if (!ok)
            {
                if (!locked) NoteFailure(now);
                peer.Rejected = true;
                Send(peer.Id, new JsonObject { ["t"] = "reject", ["reason"] = locked ? "Too many wrong attempts: wait a little." : "Wrong session ID or passkey." });
                peer.Out.Writer.TryComplete();   // flushes the reject, then the write loop closes the socket
                return false;
            }
            peer.Authed = true;
        }
        _incoming.Enqueue(new NetItem(NetEventKind.Message, peer.Id, body, null));
        return true;
    }


    // A 4-digit passkey is short: after a few wrong tries in a minute the host refuses everyone for half a minute.
    private const int MaxFailures = 6;
    private const long FailureWindowMs = 60_000, LockoutMs = 30_000;
    private readonly Queue<long> _failures = new();
    private long _lockedUntil;

    private void NoteFailure(long now)
    {
        lock (_failures)
        {
            _failures.Enqueue(now);
            while (_failures.Count > 0 && now - _failures.Peek() > FailureWindowMs) _failures.Dequeue();
            if (_failures.Count >= MaxFailures)
            {
                _lockedUntil = now + LockoutMs;
                _failures.Clear();
            }
        }
    }

    /// <summary>The secret a guest must present: the session ID and the passkey (the ID is not case sensitive).</summary>
    public static string Secret(string sessionId, string passkey) => sessionId.Trim().ToUpperInvariant() + "|" + passkey.Trim();

    /// <summary>A random code of <paramref name="length"/> unambiguous letters and digits.</summary>
    public static string NewShortCode(int length)
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(length);
        return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray());
    }
    private static bool CodesMatch(string a, string b)
    {
        // no early exit on the first difference
        int diff = a.Length ^ b.Length;
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    private async Task WriteLoop(Peer peer)
    {
        try
        {
            var stream = peer.Stream;
            await foreach (var bytes in peer.Out.Reader.ReadAllAsync(_stop.Token))
                await stream.WriteAsync(bytes, _stop.Token);
        }
        catch (Exception)
        {
            // the read side reports the broken connection
        }
        finally
        {
            try { peer.Client.Close(); } catch (Exception) { /* already closed */ }
        }
    }

    private void Drop(Peer peer)
    {
        _peers.TryRemove(peer.Id, out _);
        peer.Out.Writer.TryComplete();
        try { peer.Client.Close(); } catch (Exception) { /* already closed */ }
    }

    /// <summary>Host: hangs up on one guest once what was already sent to it has gone out.</summary>
    public void Kick(int peer)
    {
        if (_peers.TryGetValue(peer, out var p)) p.Out.Writer.TryComplete();
    }

    /// <summary>Lets what is queued go out (a goodbye), then closes everything.</summary>
    public void CloseSoon()
    {
        if (_disposed) return;
        try { _listener?.Stop(); } catch (Exception) { /* not started */ }
        foreach (var peer in _peers.Values) peer.Out.Writer.TryComplete();
        _ = Task.Delay(600).ContinueWith(_ => Dispose());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        try { _listener?.Stop(); } catch (Exception) { /* not started */ }
        foreach (var peer in _peers.Values) Drop(peer);
        _certificate?.Dispose();
    }

    private static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=solcite-collab", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var made = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        // Reloaded from PKCS#12: Windows cannot serve TLS with a key that only lives in memory.
        return new X509Certificate2(made.Export(X509ContentType.Pkcs12));
    }

    /// <summary>A short code the host shows and the guests type (no look-alike characters).</summary>
    public static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(6);
        return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray());
    }
}
