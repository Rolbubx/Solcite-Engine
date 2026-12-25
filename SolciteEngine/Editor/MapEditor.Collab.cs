using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using SolciteEngine.Core;
using SolciteEngine.Editor.Collab;
using SolciteEngine.Gui;
using OpenTK.Mathematics;
using SkiaSharp;

namespace SolciteEngine.Editor;

// Native collaboration: several editors work on the same scene at the same time. One hosts (the Cloud button in the
// toolbar), the others join with its address and the session code. Objects, lights and the scene's ambient/sun settings
// are mirrored live (see CollabSync); everyone sees the others' cameras as coloured markers. A guest works in a new
// scene ("Shared - <name>") that mirrors the host's scene, so the guest's own scenes are never overwritten; the project's
// files (models, textures, scripts) are shared through the project folder (the Version control button: git).
public sealed partial class MapEditor
{
    private sealed class CollabPeer
    {
        public int Id;
        public string Name = "";
        public Color4 Color;
        public Vector3 Position;
        public float Yaw, Pitch;
        public string Selection = "";
        public bool HasView;
        public GameObject? Marker;
    }

    private static readonly Color4[] PeerColors =
    {
        new(0.95f, 0.45f, 0.25f, 1f), new(0.30f, 0.75f, 0.95f, 1f), new(0.55f, 0.85f, 0.35f, 1f),
        new(0.85f, 0.45f, 0.90f, 1f), new(0.97f, 0.82f, 0.30f, 1f), new(0.40f, 0.90f, 0.75f, 1f),
    };

    private const float CollabTick = 1f / 15f;
    private const int CollabSlowEvery = 8;        // the slow checks (materials, scripts, environment) every 8th tick
    private const int CollabHeldLimit = 3000;

    private CollabNet? _net;
    private CollabSync? _sync;
    private Scene? _sharedScene;                  // host: the scene being shared; guest: the mirror of the host's scene
    private bool _awaitingWelcome;
    private bool _needsResync;
    private int _myPeerId;
    private string _hostSceneName = "";
    private string _sessionId = "";               // hosting: the ID guests type (XXXX-name)
    private string _passkey = "";                 // hosting: the 4-digit passkey
    private CollabDiscovery? _discovery;          // hosting: answers "who has this ID?" on the LAN
    private Task<(System.Net.IPAddress address, int port)?>? _finding;   // joining: looking for the host by its ID
    private string[] _hostAddresses = Array.Empty<string>();
    private string _collabStatus = "";
    private float _collabClock, _presenceClock;
    private int _collabTicks;
    private (Vector3 position, float yaw, float pitch, string selection)? _lastPresence;
    private readonly Dictionary<int, CollabPeer> _collabPeers = new();
    private readonly List<JsonObject> _held = new();   // changes that arrived while this editor was playing or in another scene

    private string _collabName = Environment.UserName.Length > 0 ? Environment.UserName : "Editor";
    private string _sessionName = "";
    private string _idPrefix = CollabNet.NewShortCode(4);   // the generated XXXX of the Session ID, kept while the popup is open
    private string _hostPasskey = Random.Shared.Next(0, 10000).ToString("D4");
    private string _joinId = "";
    private string _joinPasskey = "";
    private string _joinAddress = "";             // optional: only needed when the host is not on this network

    public bool CollabActive => _net != null;

    /// <summary>The ID the host would use now: a generated code, a dash and the name the user chose.</summary>
    private string PlannedSessionId
    {
        get
        {
            string name = new string((_sessionName.Length > 0 ? _sessionName : CleanPeerName(_collabName))
                .Select(c => char.IsLetterOrDigit(c) ? c : c is '-' or '_' ? c : ' ').ToArray())
                .Trim().Replace(' ', '-');
            if (name.Length > 20) name = name[..20];
            return $"{_idPrefix}-{(name.Length > 0 ? name : "Session")}";
        }
    }

    private static string DigitsOnly(string text) => new string(text.Where(char.IsDigit).Take(4).ToArray());

    private bool CollabLive => _sync != null && !_awaitingWelcome && !Playing && _sharedScene != null && Scene == _sharedScene;

    // ---- start / stop ------------------------------------------------------------------------------

    /// <summary>
    /// <c>--collab-host [port [id passkey]]</c> or <c>--collab-join host:port id passkey</c> (host = "auto" to look the host up
    /// by its ID on the network): start a session without the popup.
    /// </summary>
    public void StartCollabFromCommandLine(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1 && parts[0] == "host")
        {
            int port = parts.Length >= 2 && int.TryParse(parts[1], out int p) ? p : CollabNet.DefaultPort;
            StartHosting(port, parts.Length >= 3 ? parts[2] : null, parts.Length >= 4 ? parts[3] : null);
        }
        else if (parts.Length >= 4 && parts[0] == "join")
        {
            _joinAddress = parts[1] == "auto" ? "" : parts[1];
            _joinId = parts[2];
            _joinPasskey = parts[3];
            JoinSession();
        }
        else Say("Usage: --collab-host [port [id passkey]]  or  --collab-join host[:port]|auto id passkey", error: true);
    }

    private void StartHosting(int port = CollabNet.DefaultPort, string? id = null, string? passkey = null)
    {
        if (_net != null) return;
        if (Playing) { Say("Stop playing before hosting a session.", error: true); return; }
        passkey ??= _hostPasskey;
        if (passkey.Length != 4 || !passkey.All(char.IsDigit)) { Say("The passkey is 4 digits.", error: true); return; }
        id ??= PlannedSessionId;

        try
        {
            try { _net = CollabNet.StartHost(port, CollabNet.Secret(id, passkey)); }
            catch (SocketException) when (port != 0) { _net = CollabNet.StartHost(0, CollabNet.Secret(id, passkey)); }   // port taken: any free one
        }
        catch (SocketException e)
        {
            _net = null;
            Say($"Could not host: {e.Message}", error: true);
            return;
        }

        _sessionId = id;
        _passkey = passkey;
        ClearHistory();   // Undo is off in a session: the others' changes would be undone too
        _discovery = CollabDiscovery.StartResponder(id, _net.Port);
        _myPeerId = 0;
        _sharedScene = Scene;
        _sync = NewSync();
        _sync.Prime();
        _hostAddresses = LocalAddresses();
        Say($"Hosting '{Scene.Name}'. Session ID: {id}, passkey: {passkey}. " + (_discovery != null
            ? "Guests on your network join with the ID and passkey alone."
            : "Automatic discovery is unavailable (port 8778 is taken): guests must enter your address too.") +
            $" Port {_net.Port}; plain TCP, so use a LAN, a VPN or an SSH tunnel.");
    }

    /// <summary>Joins with the Project ID and passkey: the host is found on the network by its ID, unless an address was given.</summary>
    private void JoinSession()
    {
        if (_net != null || _finding != null) return;
        if (Playing) { Say("Stop playing before joining a session.", error: true); return; }
        string id = _joinId.Trim();
        if (id.Length == 0) { Say("Give the Project ID.", error: true); return; }
        if (_joinPasskey.Length != 4 || !_joinPasskey.All(char.IsDigit)) { Say("The passkey is 4 digits.", error: true); return; }

        string address = _joinAddress.Trim();
        if (address.Length == 0)
        {
            _collabStatus = "Searching the network...";
            Say("Searching the network for that Project ID...");
            _finding = CollabDiscovery.FindAsync(id);
            return;
        }

        int colon = address.LastIndexOf(':');
        int port = CollabNet.DefaultPort;
        if (colon > 0 && int.TryParse(address[(colon + 1)..], out int typed) && typed is > 0 and <= 65535)
        {
            port = typed;
            address = address[..colon];
        }
        ConnectTo(address, port);
    }

    private void ConnectTo(string address, int port)
    {
        _net = CollabNet.Join(address, port, CollabNet.Secret(_joinId, _joinPasskey), CleanPeerName(_collabName));
        ClearHistory();
        _awaitingWelcome = true;
        _collabStatus = "Connecting...";
        _lastHostMessage = Environment.TickCount64;
        Say($"Joining {address}:{port}...");
    }

    /// <summary>The network search finished: connect to what it found.</summary>
    private void CheckFinding()
    {
        if (_finding is not { IsCompleted: true } finding) return;
        _finding = null;
        _collabStatus = "";
        if (finding.IsFaulted || finding.Result is not { } found)
        {
            Say("No host answered for that Project ID on your network. Check the ID, or enter the host's address (use the host's IP, e.g. over a VPN).", error: true);
            return;
        }
        ConnectTo(found.address.ToString(), found.port);
    }

    private void EndCollab(string? reason = null, bool tellOthers = true)
    {
        if (_net == null) return;
        _discovery?.Dispose();
        _discovery = null;
        if (tellOthers && _net.IsHost) _net.Broadcast(new JsonObject { ["t"] = "end" });
        _net.CloseSoon();
        _net = null;
        _sync = null;
        ClearHistory();   // start again from the scene as the session left it
        _awaitingWelcome = false;
        _held.Clear();
        _heard.Clear();
        _lastHostMessage = 0;
        _needsResync = false;
        _lastPresence = null;
        foreach (var peer in _collabPeers.Values) peer.Marker?.Destroy();
        _collabPeers.Clear();
        Say(reason ?? "Left the collaboration session." + (_sharedScene != null && _myPeerId != 0 ? $" The scene '{_sharedScene.Name}' stays in your project: rename or delete it." : ""));
        _sharedScene = null;
        _collabStatus = "";
    }

    private CollabSync NewSync() => new(() => _sharedScene!, Paths, name => Scripts.AllTypes.FirstOrDefault(t => t.FullName == name), Say, OnSyncRemoving, _window.Renderer.Post.Saail);

    private void OnSyncRemoving(object removed)
    {
        if (removed is GameObject o)
        {
            if (Selected is { } selected && o.Contains(selected)) Selected = null;
        }
        else if (removed is Light light && SelectedLight == light) SelectLight(null);
        else if (removed is Water water && SelectedWater == water) SelectWater(null);
        else if (removed is Core.Fluid.FluidVolume fluid && SelectedFluid == fluid) SelectFluid(null);
    }

    // ---- per frame (called from Update) ------------------------------------------------------------

    private void TickCollab(float deltaTime)
    {
        CheckFinding();
        if (_net == null) return;
        while (_net != null && _net.TryDequeue(out var item)) HandleNet(item);
        if (_net == null) return;
        if (!CheckHeartbeat()) return;

        if (_awaitingWelcome)
        {
            if (!_net.IsHost && _net.Status != "Connected") _collabStatus = _net.Status;
            else _collabStatus = "Connected, waiting for the host...";
            return;
        }
        if (_sync == null || _sharedScene == null) return;

        // The shared scene was deleted, or (host) another scene was opened.
        if (!_scenes.Contains(_sharedScene))
        {
            if (!_net.IsHost) { EndCollab("The shared scene was deleted: you left the session."); return; }
            RetargetHost();
        }
        else if (_net.IsHost && !Playing && Scene != _sharedScene) RetargetHost();

        if (!CollabLive)   // playing, or another scene is open: changes wait in _held
        {
            foreach (var peer in _collabPeers.Values)
                if (peer.Marker != null) peer.Marker.Visible = false;
            return;
        }

        FlushHeld();

        _collabClock += deltaTime;
        if (_collabClock >= CollabTick)
        {
            _collabClock = 0f;
            bool slow = ++_collabTicks % CollabSlowEvery == 0;
            foreach (var op in _sync.Poll(slow)) _net.Broadcast(op);
        }

        _presenceClock += deltaTime;
        if (_presenceClock >= 0.1f)
        {
            _presenceClock = 0f;
            SendPresence();
        }
        UpdateMarkers();
    }

    /// <summary>The host opened another scene: share that one instead and give every guest its content.</summary>
    private void RetargetHost()
    {
        _sharedScene = Scene;
        _sync!.Prime();
        _held.Clear();
        _net!.Broadcast(new JsonObject { ["t"] = "snapshot", ["scene"] = _sharedScene.Name, ["snapshot"] = _sync.Snapshot() });
        Say($"Now sharing '{_sharedScene.Name}'.");
    }

    private void FlushHeld()
    {
        if (_held.Count == 0 && !_needsResync) return;
        if (_needsResync && !_net!.IsHost)
        {
            _needsResync = false;
            _held.Clear();
            _net.Send(0, new JsonObject { ["t"] = "resync" });
            return;
        }
        var ops = _held.ToList();
        _held.Clear();
        foreach (var op in ops) _sync!.Apply(op);
    }

    private void ApplyRemote(JsonObject op)
    {
        if (CollabLive && _held.Count == 0) { _sync!.Apply(op); return; }
        if (_held.Count >= CollabHeldLimit)
        {
            _held.Clear();
            _needsResync = true;   // too much piled up: take a fresh snapshot instead
        }
        else _held.Add(op);
    }

    // ---- messages ----------------------------------------------------------------------------------

    // ---- heartbeat: a connection that goes silent (crash, cable, sleep) is dropped, on both sides ---

    private const long SilenceLimitMs = 12_000;
    private const long PingEveryMs = 3_000;
    private long _lastPing, _lastHostMessage;
    private readonly Dictionary<int, long> _heard = new();

    /// <summary>The host pings every few seconds and drops guests that stay silent; a guest leaves when the host does. False = the session ended.</summary>
    private bool CheckHeartbeat()
    {
        long now = Environment.TickCount64;
        if (_net!.IsHost)
        {
            if (now - _lastPing >= PingEveryMs)
            {
                _lastPing = now;
                _net.Broadcast(new JsonObject { ["t"] = "ping" });
            }
            foreach (var id in _collabPeers.Keys.ToList())
            {
                if (now - _heard.GetValueOrDefault(id, now) <= SilenceLimitMs) continue;
                Say($"{_collabPeers[id].Name} stopped answering: disconnected.");
                _net.Kick(id);
                GuestLeft(id);
            }
            return true;
        }

        if (_lastHostMessage != 0 && now - _lastHostMessage > SilenceLimitMs)
        {
            EndCollab("The host stopped answering: you were disconnected.", tellOthers: false);
            return false;
        }
        return true;
    }

    private void HandleNet(NetItem item)
    {
        if (_net!.IsHost) _heard[item.From] = Environment.TickCount64;
        else _lastHostMessage = Environment.TickCount64;

        if (item.Kind == NetEventKind.Closed)
        {
            if (_net!.IsHost) GuestLeft(item.From);
            else EndCollab($"Disconnected from the host: {item.Reason}", tellOthers: false);
            return;
        }

        var body = item.Body!;
        try
        {
            string type = body["t"]?.GetValue<string>() ?? "";
            if (_net!.IsHost) HandleAsHost(item.From, type, body);
            else HandleAsGuest(type, body);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or InvalidCastException or ArgumentException or KeyNotFoundException)
        {
            Say($"Collaboration: ignored a malformed message ({e.Message}).", error: true);   // a peer sent something we cannot read
        }
    }

    private void HandleAsHost(int from, string type, JsonObject body)
    {
        switch (type)
        {
            case "hello":
                GuestJoined(from, body);
                break;
            case "add" or "set" or "del":
                if (_sync == null || !_collabPeers.ContainsKey(from)) break;
                _net!.Broadcast(body, except: from);
                ApplyRemote(body);
                break;
            case "cam":
                if (!_collabPeers.TryGetValue(from, out var peer)) break;
                body["id"] = from;
                ReadPresence(peer, body);
                _net!.Broadcast(body, except: from);
                break;
            case "pong":
                break;   // only there to show the guest is alive (HandleNet noted it)
            case "resync":
                if (_sync != null && _collabPeers.ContainsKey(from) && !Playing)
                    _net!.Send(from, new JsonObject { ["t"] = "snapshot", ["scene"] = _sharedScene!.Name, ["snapshot"] = _sync.Snapshot() });
                break;
        }
    }

    private void GuestJoined(int id, JsonObject hello)
    {
        if (_sync == null || _sharedScene == null) return;
        if (Playing)
        {
            _net!.Send(id, new JsonObject { ["t"] = "reject", ["reason"] = "The host is playing: try again once they press Stop." });
            _net.Kick(id);
            return;
        }
        if ((hello["v"]?.GetValue<int>() ?? 0) != CollabNet.Protocol)
        {
            _net!.Send(id, new JsonObject { ["t"] = "reject", ["reason"] = "Different editor versions: update both to the same release." });
            _net.Kick(id);
            return;
        }

        var peer = new CollabPeer { Id = id, Name = CleanPeerName(hello["name"]?.GetValue<string>()), Color = PeerColors[id % PeerColors.Length] };
        _collabPeers[id] = peer;

        var everyone = new JsonArray(PeerJson(0, _collabName, PeerColors[0]));
        foreach (var p in _collabPeers.Values) everyone.Add(PeerJson(p.Id, p.Name, p.Color));
        _net!.Send(id, new JsonObject
        {
            ["t"] = "welcome",
            ["id"] = id,
            ["scene"] = _sharedScene.Name,
            ["peers"] = everyone,
            ["snapshot"] = _sync.Snapshot(),
        });
        _net.Broadcast(new JsonObject { ["t"] = "join", ["peer"] = PeerJson(id, peer.Name, peer.Color) }, except: id);
        Say($"{peer.Name} joined the session.");
    }

    private void GuestLeft(int id)
    {
        _heard.Remove(id);
        if (!_collabPeers.Remove(id, out var peer)) return;
        peer.Marker?.Destroy();
        _net!.Broadcast(new JsonObject { ["t"] = "leave", ["id"] = id });
        Say($"{peer.Name} left the session.");
    }

    private void HandleAsGuest(string type, JsonObject body)
    {
        switch (type)
        {
            case "reject":
                EndCollab($"The host refused the connection: {body["reason"]?.GetValue<string>()}", tellOthers: false);
                break;
            case "ping":
                _net!.Send(0, new JsonObject { ["t"] = "pong" });
                break;
            case "end":
                EndCollab("The host ended the session.", tellOthers: false);
                break;
            case "welcome":
                BecomeGuest(body);
                break;
            case "snapshot":
                if (_sync == null || _sharedScene == null || body["snapshot"] is not JsonObject snapshot) break;
                _hostSceneName = body["scene"]?.GetValue<string>() ?? _hostSceneName;
                _held.Clear();
                _sync.ApplySnapshot(snapshot);
                _collabStatus = "";
                break;
            case "add" or "set" or "del":
                if (_sync != null) ApplyRemote(body);
                break;
            case "join":
                if (body["peer"] is JsonObject joined && ReadPeer(joined) is { } newcomer)
                {
                    _collabPeers[newcomer.Id] = newcomer;
                    Say($"{newcomer.Name} joined the session.");
                }
                break;
            case "leave":
                if (_collabPeers.Remove(body["id"]?.GetValue<int>() ?? -1, out var gone))
                {
                    gone.Marker?.Destroy();
                    Say($"{gone.Name} left the session.");
                }
                break;
            case "cam":
                if (_collabPeers.TryGetValue(body["id"]?.GetValue<int>() ?? -1, out var peer)) ReadPresence(peer, body);
                break;
        }
    }

    /// <summary>The host's welcome: build the mirror scene and fill it with the host's snapshot.</summary>
    private void BecomeGuest(JsonObject welcome)
    {
        if (!_awaitingWelcome || welcome["snapshot"] is not JsonObject snapshot) return;
        _myPeerId = welcome["id"]?.GetValue<int>() ?? 1;
        _hostSceneName = welcome["scene"]?.GetValue<string>() ?? "Scene";

        _collabPeers.Clear();
        if (welcome["peers"] is JsonArray peers)
            foreach (var p in peers.OfType<JsonObject>())
                if (ReadPeer(p) is { } peer && peer.Id != _myPeerId) _collabPeers[peer.Id] = peer;

        var mirror = new Scene { Name = UniqueSceneName($"Shared - {_hostSceneName}"), Simulate = false };
        mirror.Sun = new Sun { TimeOfDay = 15f, Latitude = -30f, Declination = 23f, NorthRotation = -40f, Intensity = 2.2f };
        mirror.Skybox = new Skybox(new PhysicalSky { Clouds = new CloudLayer() });
        _scenes.Add(mirror);
        OpenScene(mirror);
        _sharedScene = mirror;

        _sync = NewSync();
        _awaitingWelcome = false;
        _sync.ApplySnapshot(snapshot);
        _collabStatus = "";
        Say($"Joined the session: you are working in '{mirror.Name}', a live copy of the host's '{_hostSceneName}'. " +
            "Models, textures and scripts come from your own copy of the project (pull it with Version control if something is missing).");
    }

    // ---- presence ----------------------------------------------------------------------------------

    private void SendPresence()
    {
        var camera = _window.Camera;
        string selection = SelectedLight?.Name ?? Selected?.Name ?? "";
        var now = (camera.Position, camera.Yaw, camera.Pitch, selection);
        if (_lastPresence == now) return;
        _lastPresence = now;

        var message = new JsonObject
        {
            ["t"] = "cam",
            ["pos"] = new JsonArray(camera.Position.X, camera.Position.Y, camera.Position.Z),
            ["yaw"] = camera.Yaw,
            ["pitch"] = camera.Pitch,
            ["sel"] = selection,
        };
        if (_net!.IsHost) message["id"] = 0;
        _net.Broadcast(message);
    }

    private static void ReadPresence(CollabPeer peer, JsonObject body)
    {
        if (body["pos"] is JsonArray { Count: 3 } p)
            peer.Position = new Vector3(p[0]!.GetValue<float>(), p[1]!.GetValue<float>(), p[2]!.GetValue<float>());
        peer.Yaw = body["yaw"]?.GetValue<float>() ?? peer.Yaw;
        peer.Pitch = body["pitch"]?.GetValue<float>() ?? peer.Pitch;
        peer.Selection = body["sel"]?.GetValue<string>() ?? "";
        peer.HasView = true;
    }

    /// <summary>Places each other person's camera marker (a camera body in their colour, drawn on top of nothing: it is an editor helper).</summary>
    private void UpdateMarkers()
    {
        foreach (var peer in _collabPeers.Values)
        {
            if (!peer.HasView) continue;
            if (peer.Marker == null || peer.Marker.IsDestroyed)
            {
                peer.Marker = new GameObject(Utils.Primitives.CameraBody(), peer.Position)
                {
                    Name = $"{peer.Name} (collaborator)",
                    Color = peer.Color,
                    Unlit = true,
                    CastShadow = false,
                    ReceiveShadow = false,
                    Collision = CollisionMode.None,
                    EditorOnly = true,
                };
                Scene.Add(peer.Marker);
            }
            else if (peer.Marker.Scene != Scene)
            {
                peer.Marker.Scene?.Remove(peer.Marker);
                Scene.Add(peer.Marker);
            }

            var front = new Vector3(
                MathF.Cos(MathHelper.DegreesToRadians(peer.Pitch)) * MathF.Cos(MathHelper.DegreesToRadians(peer.Yaw)),
                MathF.Sin(MathHelper.DegreesToRadians(peer.Pitch)),
                MathF.Cos(MathHelper.DegreesToRadians(peer.Pitch)) * MathF.Sin(MathHelper.DegreesToRadians(peer.Yaw)));
            peer.Marker.Position = peer.Position;
            if (front.LengthSquared > 1e-6f) peer.Marker.LookAt(peer.Position + front);
            peer.Marker.Visible = true;
        }
    }

    // ---- UI ----------------------------------------------------------------------------------------

    private void DrawCollabPopup()
    {
        var g = G;
        if (!g.BeginPopup("##collab", 400f, 520f)) return;
        g.Heading("Collaboration");

        if (_net == null)
        {
            g.TextWrapped("Host this scene so others can edit it with you, live. Share the Session ID and the passkey; they join with the " +
                          "'Join project' button next to Projects. Connections are plain TCP: use a LAN, a VPN or an SSH tunnel.", dim: true);
            g.Spacing(4f);
            g.InputText("Your name", ref _collabName, "shown to the others");

            g.SeparatorText("Host this scene");
            g.InputText("Session name", ref _sessionName, CleanPeerName(_collabName));
            string id = PlannedSessionId;
            g.TextWrapped("Session ID:  " + id);
            if (g.Button("Copy Session ID")) CopyToClipboard(id, "Session ID");
            g.InputText("Passkey", ref _hostPasskey, "4 digits");
            _hostPasskey = DigitsOnly(_hostPasskey);
            if (g.Button("Start hosting", 0f, ButtonStyle.Primary)) StartHosting();
            g.TextWrapped($"Shares '{Scene.Name}': objects, lights, water, sun, sky, rain and grass.", dim: true);
        }
        else if (_net.IsHost)
        {
            g.TextWrapped($"Hosting '{_sharedScene?.Name}'.");
            g.TextWrapped("Session ID:  " + _sessionId);
            if (g.Button("Copy Session ID")) CopyToClipboard(_sessionId, "Session ID");
            g.TextWrapped("Passkey:  " + _passkey);
            g.TextWrapped(_discovery != null
                ? "Guests on your network find you with the ID alone."
                : $"No automatic discovery: guests also enter your address and port {_net.Port}.", dim: true);
            if (_hostAddresses.Length > 0) g.TextWrapped("Addresses: " + string.Join(", ", _hostAddresses) + $"  (port {_net.Port})", dim: true);
            DrawPeerList(g);
            g.Spacing(4f);
            if (g.Button("Stop hosting", 0f, ButtonStyle.Danger)) EndCollab("Stopped hosting.");
        }
        else
        {
            g.TextWrapped(_awaitingWelcome ? _collabStatus : $"Connected: '{_sharedScene?.Name}' mirrors the host's '{_hostSceneName}'.");
            if (!_awaitingWelcome)
            {
                DrawPeerList(g);
                if (g.Button("Resync from the host"))
                {
                    _held.Clear();
                    _net.Send(0, new JsonObject { ["t"] = "resync" });
                }
                g.Tooltip("Replace your copy with the host's current scene (use it if something looks out of step).");
            }
            g.Spacing(4f);
            if (g.Button("Leave", 0f, ButtonStyle.Danger)) EndCollab();
        }

        if (_net != null && !_awaitingWelcome && !CollabLive)
            g.TextWrapped(Playing ? "Sync is paused while you play: changes are applied when you press Stop."
                                  : $"Sync is paused: open '{_sharedScene?.Name}' to keep working together.", dim: true);
        g.EndPopup();
    }

    /// <summary>The "Join project" popup next to Projects: the Project ID and the passkey the host shared.</summary>
    private void DrawJoinPopup()
    {
        var g = G;
        if (!g.BeginPopup("##joinproject", 380f, 420f)) return;
        g.Heading("Join project");

        if (_net != null)
        {
            g.TextWrapped(_net.IsHost ? "You are hosting a session: see the Collaboration button." : "You are in a session: see the Collaboration button to leave it.", dim: true);
            g.EndPopup();
            return;
        }
        if (_finding != null)
        {
            g.TextWrapped("Searching the network for that Project ID...", dim: true);
            if (g.Button("Cancel")) { _finding = null; _collabStatus = ""; }
            g.EndPopup();
            return;
        }

        g.TextWrapped("Ask the host for the Project ID and the passkey. You then work in a new scene, 'Shared - <name>', that mirrors theirs; " +
                      "your own scenes are not touched.", dim: true);
        g.Spacing(4f);
        g.InputText("Your name", ref _collabName, "shown to the others");
        g.InputText("Project ID", ref _joinId, "ABCD-name");
        g.InputText("Passkey", ref _joinPasskey, "4 digits");
        _joinPasskey = DigitsOnly(_joinPasskey);
        if (g.Button("Paste ID")) _joinId = _window.ClipboardString?.Trim() ?? "";
        g.SameLine();
        if (g.Button("Join", 0f, ButtonStyle.Primary)) JoinSession();

        g.SeparatorText("Not on the same network?");
        g.InputText("Host address", ref _joinAddress, "203.0.113.5 or 10.8.0.2:8777");
        g.TextWrapped("Only needed over a VPN or the internet (where the ID cannot be looked up). Leave it empty on a LAN.", dim: true);
        g.EndPopup();
    }

    private void CopyToClipboard(string text, string what)
    {
        _window.ClipboardString = text;
        Say($"{what} copied to the clipboard.");
    }

    private void DrawPeerList(Gui.Gui g)
    {
        g.SeparatorText($"People ({_collabPeers.Count + 1})");
        g.TextWrapped($"{_collabName} (you)");
        foreach (var peer in _collabPeers.Values)
            g.TextWrapped($"{peer.Name}" + (peer.Selection.Length > 0 ? $"  ·  {peer.Selection}" : ""), dim: true);
    }

    /// <summary>A "Live" chip and a name tag over each collaborator's camera.</summary>
    private void DrawCollabOverlay()
    {
        if (_net == null || _awaitingWelcome) return;
        var g = G;
        var vp = _window.Viewport;
        const WindowFlags flags = WindowFlags.Fixed | WindowFlags.NoBackground | WindowFlags.NoScroll | WindowFlags.ClickThrough;
        if (!g.Begin("##collaboverlay", vp, flags)) { g.End(); return; }

        string text = CollabLive ? $"● Live  ·  {_collabPeers.Count + 1} editing" : "Sync paused";
        var chip = new UiRect(vp.X + 12f, vp.Y + 12f, g.MeasureText(text, 12f, FontWeight.Medium) + 24f, 26f);
        g.PanelRect(chip, CollabLive ? new SKColor(40, 150, 90, 230) : new SKColor(150, 110, 30, 230), g.Theme.Rounding, SKColors.Transparent);
        g.LabelRect(chip, text, SKColors.White, 12f, FontWeight.Medium, TextAlign.Center);

        if (CollabLive && !Playing)
        {
            var camera = _window.Camera;
            var view = camera.ViewMatrix * camera.ProjectionMatrix;
            foreach (var peer in _collabPeers.Values)
            {
                if (!peer.HasView) continue;
                var clip = Vector4.TransformRow(new Vector4(peer.Position + Vector3.UnitY * 0.5f, 1f), view);
                if (clip.W <= 0.05f) continue;
                float x = vp.X + (clip.X / clip.W * 0.5f + 0.5f) * vp.Width;
                float y = vp.Y + (1f - (clip.Y / clip.W * 0.5f + 0.5f)) * vp.Height;
                if (x < vp.X || x > vp.Right || y < vp.Y || y > vp.Bottom) continue;

                string tag = peer.Name + (peer.Selection.Length > 0 ? $"  ›  {peer.Selection}" : "");
                var rect = new UiRect(x - 4f, y - 13f, g.MeasureText(tag, 12f, FontWeight.Medium) + 16f, 22f);
                var color = new SKColor((byte)(peer.Color.R * 255f), (byte)(peer.Color.G * 255f), (byte)(peer.Color.B * 255f), 235);
                g.PanelRect(rect, color, g.Theme.Rounding, SKColors.Transparent);
                g.LabelRect(rect, tag, SKColors.Black, 12f, FontWeight.Medium, TextAlign.Center);
            }
        }
        g.End();
    }

    // ---- helpers -----------------------------------------------------------------------------------

    private static string CleanPeerName(string? name)
    {
        string clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > 24) clean = clean[..24];
        return clean.Length > 0 ? clean : "Guest";
    }

    private static JsonObject PeerJson(int id, string name, Color4 color) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["color"] = new JsonArray(color.R, color.G, color.B),
    };

    private static CollabPeer? ReadPeer(JsonObject json)
    {
        if (json["id"]?.GetValue<int>() is not { } id) return null;
        var color = PeerColors[Math.Abs(id) % PeerColors.Length];
        if (json["color"] is JsonArray { Count: 3 } c)
            color = new Color4(c[0]!.GetValue<float>(), c[1]!.GetValue<float>(), c[2]!.GetValue<float>(), 1f);
        return new CollabPeer { Id = id, Name = CleanPeerName(json["name"]?.GetValue<string>()), Color = color };
    }

    private static string[] LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString())
                .Distinct()
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return Array.Empty<string>();
        }
    }
}
