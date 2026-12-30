using OpenTK.Mathematics;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using SolciteEngine.Editor.Collab;

namespace SolciteEngine.Tests;

public class CollabNetTests
{
    private static NetItem Next(CollabNet net, int timeoutMs = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (net.TryDequeue(out var item)) return item;
            Thread.Sleep(5);
        }
        throw new TimeoutException("nothing arrived");
    }

    [Fact]
    public void GuestWithTheRightCode_IsHeardByTheHost_AndHearsItBack()
    {
        using var host = CollabNet.StartHost(0, "ABC234");
        using var guest = CollabNet.Join("127.0.0.1", host.Port, "ABC234", "Ada");

        var hello = Next(host);
        Assert.Equal(NetEventKind.Message, hello.Kind);
        Assert.Equal("hello", hello.Body!["t"]!.GetValue<string>());
        Assert.Equal("Ada", hello.Body["name"]!.GetValue<string>());

        host.Send(hello.From, new JsonObject { ["t"] = "welcome", ["id"] = hello.From });
        var welcome = Next(guest);
        Assert.Equal("welcome", welcome.Body!["t"]!.GetValue<string>());

        guest.Broadcast(new JsonObject { ["t"] = "set", ["nid"] = "x" });
        var set = Next(host);
        Assert.Equal(hello.From, set.From);
        Assert.Equal("x", set.Body!["nid"]!.GetValue<string>());
    }

    [Fact]
    public void WrongCode_IsRejected_AndNothingReachesTheEditor()
    {
        using var host = CollabNet.StartHost(0, "ABC234");
        using var guest = CollabNet.Join("127.0.0.1", host.Port, "WRONG1", "Mallory");

        var answer = Next(guest);
        Assert.Equal("reject", answer.Body!["t"]!.GetValue<string>());
        Assert.False(host.TryDequeue(out _));   // the host's editor never saw the hello
        Assert.Equal(0, host.GuestCount);
    }

    [Fact]
    public void HostBroadcast_ReachesEveryGuest_ExceptTheOneLeftOut()
    {
        using var host = CollabNet.StartHost(0, "ABC234");
        using var a = CollabNet.Join("127.0.0.1", host.Port, "ABC234", "A");
        using var b = CollabNet.Join("127.0.0.1", host.Port, "ABC234", "B");
        // Whichever hello comes first, the guest it came from is left out of the broadcast.
        var firstHello = Next(host);
        Next(host);
        int first = firstHello.From;
        bool firstIsA = firstHello.Body!["name"]!.GetValue<string>() == "A";
        var left = firstIsA ? a : b;
        var heard = firstIsA ? b : a;

        host.Broadcast(new JsonObject { ["t"] = "set", ["n"] = 1 }, except: first);
        Assert.Equal(1, Next(heard).Body!["n"]!.GetValue<int>());
        Thread.Sleep(150);
        Assert.False(left.TryDequeue(out _));
    }

    [Fact]
    public void GuestLeaving_IsReportedToTheHost()
    {
        using var host = CollabNet.StartHost(0, "ABC234");
        var guest = CollabNet.Join("127.0.0.1", host.Port, "ABC234", "Ada");
        int id = Next(host).From;

        guest.Dispose();
        var left = Next(host);
        Assert.Equal(NetEventKind.Closed, left.Kind);
        Assert.Equal(id, left.From);
    }

    [Fact]
    public void ConnectingToNothing_ReportsAnError()
    {
        using var guest = CollabNet.Join("127.0.0.1", 1, "ABC234", "Ada");
        var item = Next(guest, 10_000);
        Assert.Equal(NetEventKind.Closed, item.Kind);
        Assert.StartsWith("Could not connect", item.Reason);
    }

    [Fact]
    public async Task NothingReadableGoesOverTheWire()
    {
        using var host = CollabNet.StartHost(0, "SECRET-CODE-42");
        // A relay that keeps a copy of everything, as someone listening on the network would
        var relay = new TcpListener(IPAddress.Loopback, 0);
        relay.Start();
        var seen = new MemoryStream();
        async Task Pump(NetworkStream from, NetworkStream to)
        {
            var buffer = new byte[4096];
            try
            {
                int n;
                while ((n = await from.ReadAsync(buffer)) > 0)
                {
                    lock (seen) seen.Write(buffer, 0, n);
                    await to.WriteAsync(buffer.AsMemory(0, n));
                }
            }
            catch (Exception) { /* the test is over */ }
        }
        using var toHost = new TcpClient();
        var relaying = Task.Run(async () =>
        {
            using var fromGuest = await relay.AcceptTcpClientAsync();
            await toHost.ConnectAsync(IPAddress.Loopback, host.Port);
            await Task.WhenAny(Pump(fromGuest.GetStream(), toHost.GetStream()), Pump(toHost.GetStream(), fromGuest.GetStream()));
        });

        var guest = CollabNet.Join("127.0.0.1", ((IPEndPoint)relay.LocalEndpoint).Port, "SECRET-CODE-42", "Ada-Lovelace");
        var hello = Next(host);
        Assert.Equal("Ada-Lovelace", hello.Body!["name"]!.GetValue<string>());
        host.Send(hello.From, new JsonObject { ["t"] = "welcome", ["note"] = "a-private-scene" });
        Assert.Equal("a-private-scene", Next(guest).Body!["note"]!.GetValue<string>());
        guest.Dispose();
        await relaying.WaitAsync(TimeSpan.FromSeconds(5));
        relay.Stop();

        string wire;
        lock (seen) wire = Encoding.Latin1.GetString(seen.ToArray());
        Assert.DoesNotContain("SECRET-CODE-42", wire);
        Assert.DoesNotContain("Ada-Lovelace", wire);
        Assert.DoesNotContain("a-private-scene", wire);
    }

    [Fact]
    public void AnUnencryptedGuest_IsNotHeard()
    {
        using var host = CollabNet.StartHost(0, "ABC234");
        using var old = new TcpClient("127.0.0.1", host.Port);
        old.GetStream().Write("{\"t\":\"hello\",\"code\":\"ABC234\",\"name\":\"Old\"}\n"u8);
        Thread.Sleep(500);
        Assert.False(host.TryDequeue(out _));
        Assert.Equal(0, host.GuestCount);
    }

    [Fact]
    public void NewCode_HasSixUnambiguousCharacters()
    {
        string code = CollabNet.NewCode();
        Assert.Equal(6, code.Length);
        Assert.DoesNotContain(code, c => "01OIL".Contains(c));
    }
}

public class CollabAccessTests
{
    private static NetItem Next(CollabNet net, int timeoutMs = 5000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (net.TryDequeue(out var item)) return item;
            Thread.Sleep(5);
        }
        throw new TimeoutException("nothing arrived");
    }

    [Fact]
    public void Secret_IgnoresTheCaseOfTheId_ButNotThePasskey()
    {
        Assert.Equal(CollabNet.Secret("ab12-Ada", "1234"), CollabNet.Secret(" AB12-ada ", "1234"));
        Assert.NotEqual(CollabNet.Secret("AB12-ada", "1234"), CollabNet.Secret("AB12-ada", "1235"));
    }

    [Fact]
    public void AGuestWithTheIdAndPasskey_GetsIn_AWrongPasskeyDoesNot()
    {
        using var host = CollabNet.StartHost(0, CollabNet.Secret("AB12-Ada", "4821"));

        using var bad = CollabNet.Join("127.0.0.1", host.Port, CollabNet.Secret("AB12-Ada", "0000"), "Eve");
        Assert.Equal("reject", Next(bad).Body!["t"]!.GetValue<string>());

        using var good = CollabNet.Join("127.0.0.1", host.Port, CollabNet.Secret("ab12-ada", "4821"), "Ada");
        Assert.Equal("hello", Next(host).Body!["t"]!.GetValue<string>());
    }

    [Fact]
    public void AfterTooManyWrongPasskeys_EvenTheRightOneWaits()
    {
        using var host = CollabNet.StartHost(0, CollabNet.Secret("AB12-Ada", "4821"));
        for (int i = 0; i < 6; i++)
        {
            using var bad = CollabNet.Join("127.0.0.1", host.Port, CollabNet.Secret("AB12-Ada", i.ToString("D4")), "Eve");
            Assert.Equal("reject", Next(bad).Body!["t"]!.GetValue<string>());
        }

        using var right = CollabNet.Join("127.0.0.1", host.Port, CollabNet.Secret("AB12-Ada", "4821"), "Ada");
        var answer = Next(right);
        Assert.Equal("reject", answer.Body!["t"]!.GetValue<string>());
        Assert.Contains("Too many", answer.Body["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheHostIsFoundByItsId_AndOnlyByItsId()
    {
        const int port = 48778;   // not the default, so a running editor does not interfere
        using var responder = CollabDiscovery.StartResponder("AB12-Ada", 8777, port);
        Assert.NotNull(responder);

        var found = await CollabDiscovery.FindAsync("ab12-ADA", 2000, port);
        Assert.NotNull(found);
        Assert.Equal(8777, found!.Value.port);

        Assert.Null(await CollabDiscovery.FindAsync("ZZZZ-nobody", 600, port));
    }

    [Fact]
    public void FlowingWater_IsTheSameOnBothMachines_AndDoesNotEcho()
    {
        var hostScene = new Core.Scene { Simulate = false };
        var guestScene = new Core.Scene { Simulate = false };
        var said = new List<string>();
        CollabSync Sync(Core.Scene scene) => new(() => scene, null, _ => null, (text, _) => said.Add(text), _ => { });
        var host = Sync(hostScene);
        var guest = Sync(guestScene);
        // As it goes over the wire: text
        void Send(CollabSync from, CollabSync to, bool slow = true)
        {
            foreach (var op in from.Poll(slow)) to.Apply(JsonNode.Parse(op.ToJsonString())!.AsObject());
        }

        var fluid = new Core.Fluid.FluidVolume(1f, 2f, 3f, 8f, 6f, 0.5f) { Name = "River" };
        fluid.AddWater(new Vector3(1f, 3f, 3f), 5f, 1f);
        fluid.Sources.Add(new Core.Fluid.FluidSource { Rate = 0.7f });
        hostScene.Add(fluid);
        host.Prime();
        guest.ApplySnapshot(JsonNode.Parse(host.Snapshot().ToJsonString())!.AsObject());

        var mirror = Assert.Single(guestScene.Fluids);
        Assert.Equal(("River", 16, 12, 0.5f), (mirror.Name, mirror.CellsX, mirror.CellsZ, mirror.CellSize));
        Assert.Equal(5.0, mirror.TotalVolume, 0.01);
        Assert.Equal(0.7f, Assert.Single(mirror.Sources).Rate);
        Assert.Empty(guest.Poll(slow: true));
        for (int i = 0; i < 60; i++) fluid.Step();
        Assert.Empty(host.Poll(slow: true));   // each machine lets it flow by itself

        // The guest pours and makes it bigger
        mirror.SetBox(new Vector3(1f, 2f, 3f), 12f, 6f, 0.5f);
        mirror.AddWater(new Vector3(1f, 3f, 3f), 2f, 1f);
        Send(guest, host, slow: false);
        Send(guest, host);
        Assert.Equal(12f, fluid.Width);
        Assert.Equal(7.0, fluid.TotalVolume, 0.01);
        Assert.Empty(host.Poll(slow: true));

        hostScene.Remove(fluid);
        Send(host, guest);
        Assert.Empty(guestScene.Fluids);
        Assert.Empty(said);
    }
}
