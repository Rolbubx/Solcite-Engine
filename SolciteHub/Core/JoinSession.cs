using System.Net.Sockets;
using SolciteEngine.Editor.Collab;

namespace SolciteHub.Core;

/// <summary>What it takes to join a project someone hosts from the editor (its cloud button). A null <see cref="Host"/>: found by its ID on the local network.</summary>
public sealed record JoinSession(string Id, string Passkey, string? Host, int Port)
{
    /// <summary>The port the editor hosts on (CollabNet.DefaultPort).</summary>
    public const int DefaultPort = 8777;

    /// <summary>Reads what the user typed. Returns an error message, or null and the session.</summary>
    public static string? Parse(string? id, string? passkey, string? address, out JoinSession? session)
    {
        session = null;
        string cleanId = (id ?? "").Trim().Replace(' ', '-');
        // It becomes an argument of the editor: a leading dash would read as an option
        if (cleanId.Length == 0) return "Give the Project ID. The host sees it under the cloud button of the editor.";
        if (!char.IsLetterOrDigit(cleanId[0]) || !cleanId.All(c => char.IsLetterOrDigit(c) || c is '-' or '_')) return "That is not a Project ID: it looks like ABCD-name.";

        string cleanPasskey = (passkey ?? "").Trim();
        if (cleanPasskey.Length != 4 || !cleanPasskey.All(char.IsAsciiDigit)) return "The passkey is 4 digits.";

        string host = (address ?? "").Trim();
        int port = DefaultPort;
        int colon = host.LastIndexOf(':');
        if (colon >= 0 && host.IndexOf(':') == colon)
        {
            if (!int.TryParse(host[(colon + 1)..], out port) || port is < 1 or > 65535) return "The port after the address is a number from 1 to 65535.";
            host = host[..colon];
            if (host.Length == 0) return "Give the address before the port.";
        }
        if (host.Length > 0)
        {
            var kind = Uri.CheckHostName(host);
            if (kind == UriHostNameType.IPv6) return "The editor hosts on IPv4 only: ask the host for an address like 203.0.113.5.";
            if (kind is not (UriHostNameType.IPv4 or UriHostNameType.Dns) || host[0] == '-') return "That is not an address: it looks like 203.0.113.5 or 203.0.113.5:8777.";
        }

        session = new JoinSession(cleanId, cleanPasskey, host.Length > 0 ? host : null, port);
        return null;
    }

    /// <summary>
    /// Checks that a host is there, so that a wrong address shows before the editor starts. Returns an error message, or null
    /// and the session with the address that answered. The passkey is only checked by the editor.
    /// </summary>
    public async Task<(string? Error, JoinSession Session)> ReachAsync(CancellationToken cancel = default, int timeoutMs = 6000, int discoveryPort = CollabDiscovery.DefaultPort)
    {
        if (Host == null)
        {
            var found = await CollabDiscovery.FindAsync(Id, Math.Min(timeoutMs, 3000), discoveryPort);
            cancel.ThrowIfCancellationRequested();
            return found is { } host
                ? (null, this with { Host = host.address.ToString(), Port = host.port })
                : ("No one on your network hosts that Project ID. Check the ID, or enter the host's address.", this);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(timeoutMs);
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(Host, Port, timeout.Token);
            return (null, this);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested && e is SocketException or OperationCanceledException)
        {
            cancel.ThrowIfCancellationRequested();
            return ($"Nothing answers at {Host}:{Port}. The host must be in a session, and let TCP port {Port} through their firewall (and router, over the internet).", this);
        }
    }

    /// <summary>The editor's arguments that join, on top of the ones that open or create a project.</summary>
    public string[] Arguments => new[] { "--collab-join", Host == null ? "auto" : $"{Host}:{Port}", Id, Passkey };

    /// <summary>The name of the project made for this session.</summary>
    public string ProjectName => ProjectLibrary.CleanName("Shared " + Id);

    /// <summary>Where the editor puts that project.</summary>
    public string ProjectFolder(string location) => Path.Combine(location.Trim(), ProjectLibrary.FolderPrefix + ProjectName);
}
