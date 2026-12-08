using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Components.Electron.Host.Testing;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using MindAttic.Orchestrator.UiHost.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// UiHost's <c>/term</c> on a peer machine's tab through a fake peer (M.ORCH-T4211): a stream that drops while the gateway still
/// lists the CLI is opened again after the next mesh read with a new Hello and the keys typed meanwhile, the socket closes once
/// the gateway answers without the CLI, and a tab this machine may not type into says a watch-only Hello.
/// </summary>
public sealed class UiHostPeerTermSocketTests
{
    private const string TabId = "Omni/s-1";
    private readonly TempDirs temps = new();
    private readonly ConcurrentQueue<NamedPipeServerStream> peers = new();
    private MeshDashboardRead read = null!;
    private DashboardModel model = null!;

    [TearDown]
    public void TearDown()
    {
        while (peers.TryDequeue(out var peer)) peer.Dispose();
        temps.DeleteAll();
    }

    [Test]
    public async Task A_dropped_peer_stream_is_attached_again_with_the_keys_typed_meanwhile_until_the_gateway_drops_the_cli()
    {
        await using var app = await StartAsync(canInteract: true);
        using var socket = await AttachAsync(app);
        var first = await PeerAsync();
        var hello = TermProtocol.ReadViewerHello((await TermProtocol.ReadFrameAsync(first)).Payload);
        Assert.That(hello is { Interactive: true, Owner: true }, Is.True);

        first.Dispose();
        await socket.SendAsync("ls\r"u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);
        var second = await PeerAsync(tick: true);
        var (kind, _) = await TermProtocol.ReadFrameAsync(second);
        var (typedKind, typed) = await TermProtocol.ReadFrameAsync(second);
        Assert.Multiple(() =>
        {
            Assert.That(kind, Is.EqualTo(TermFrameKind.Hello));
            Assert.That((typedKind, Encoding.UTF8.GetString(typed)), Is.EqualTo((TermFrameKind.Input, "ls\r")));
            Assert.That(socket.State, Is.EqualTo(WebSocketState.Open));
        });

        read = Read(listed: false, canInteract: true);
        second.Dispose();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var closing = socket.ReceiveAsync(new byte[1024], timeout.Token);
        while (!closing.IsCompleted)
        {
            model.MeshFeed.Tick();
            await Task.WhenAny(closing, Task.Delay(50));
        }
        Assert.Multiple(() =>
        {
            Assert.That(closing.Result.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            Assert.That(socket.CloseStatus, Is.EqualTo(WebSocketCloseStatus.NormalClosure));
        });
    }

    [Test]
    public async Task A_peer_tab_this_machine_may_not_type_into_says_a_watch_only_hello()
    {
        await using var app = await StartAsync(canInteract: false);
        using var socket = await AttachAsync(app);

        var hello = TermProtocol.ReadViewerHello((await TermProtocol.ReadFrameAsync(await PeerAsync())).Payload);

        Assert.That(hello is { Interactive: false, Owner: false }, Is.True);
    }

    private static MeshDashboardRead Read(bool listed, bool canInteract) =>
        new("here-pc", [], ["here-pc", "Omni"], [], [new WallSource("Omni", "ann", true, null,
                listed ? [new() { Key = TabId, Gateway = "Omni", Person = "ann", Id = "s-1", CanInteract = canInteract }] : [])],
            new Dictionary<string, string?>(), [], 120, false, DateTime.UtcNow, 300, false, 60, [], "");

    /// <summary>The host over a model whose mesh read lists the peer tab's CLI; each peer connect gets one end of a new pipe,
    /// the other waiting in <see cref="peers"/>.</summary>
    private Task<ElectronTestHost> StartAsync(bool canInteract)
    {
        var dir = temps.New();
        read = Read(listed: true, canInteract);
        model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadLoginCards = static _ => null, ReadMesh = _ => read, ReadNotices = static (_, _) => null, ReadInbox = static (_, _) => null,
            ReadConsents = static _ => [], ReadPresence = static _ => null, FollowStatus = static (_, _) => Task.CompletedTask,
        };
        model.Store.SaveSettings(new OrchestratorSettings { Gateway = new GatewaySettings { Remotes = [new GatewayRemote { Name = "Omni", Url = "https://omni:7443" }] } });
        model.MeshFeed.Tick();
        model.Tabs.Put("a@b.com", new TabEntry(TabId, TabKind.Terminal, "CLI", TabState.Idle, null, "", Node: "Omni"));
        Func<PeerTabStream.Target, CancellationToken, Task<PeerTabStream.Opened>> connect = async (_, ct) =>
        {
            var pipe = "mindattic-test-peer-" + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var waiting = server.WaitForConnectionAsync(ct);
            var client = await TermSendKeys.ConnectPipeAsync(pipe, ct);
            await waiting;
            peers.Enqueue(server);
            return new PeerTabStream.Opened(client, new MemoryStream());
        };
        return UiHostTestHost.StartAsync(builder => builder.Services.AddSingleton(model).AddSingleton(connect), app => app.MapTermSocket());
    }

    /// <summary>The peer's end of the next connect; <paramref name="tick"/> reads the mesh until it comes, as the feed's timer does.</summary>
    private async Task<NamedPipeServerStream> PeerAsync(bool tick = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        NamedPipeServerStream? peer;
        while (!peers.TryDequeue(out peer))
        {
            if (tick) model.MeshFeed.Tick();
            await Task.Delay(50, timeout.Token);
        }
        return peer;
    }

    private static async Task<WebSocket> AttachAsync(ElectronTestHost app)
    {
        var socket = await app.App.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost" + TermSocket.Path), CancellationToken.None);
        var hello = new JsonObject { ["token"] = app.Token, ["sessionId"] = TabId, ["cols"] = 80, ["rows"] = 24 }.ToJsonString();
        await socket.SendAsync(Encoding.UTF8.GetBytes(hello), WebSocketMessageType.Text, true, CancellationToken.None);
        return socket;
    }
}
