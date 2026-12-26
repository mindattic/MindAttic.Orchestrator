using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5753: a machine's topics and their numbers go to its peers over the ui-sync channel and <c>/mesh/ui/stream</c>.</summary>
[TestFixture]
public sealed class PeerTopicsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private static PeerTopics Topics(string machine = "one", int gatherMs = 0) => new(machine, () => TimeSpan.FromMilliseconds(gatherMs));

    private static ChangeNotice Notice(string topic, long seq, string machine = "one", string epoch = "e1", string? key = null) =>
        new() { Topic = topic, Seq = seq, Machine = machine, Epoch = epoch, Key = key };

    private static bool Take(PeerTopics topics, ChangeNotice notice) => topics.Take(StatusEnvelope.Of(AppBus.Changed, notice, ChangeBus.Version));

    private static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow + Wait;
        while (!done())
        {
            if (DateTime.UtcNow > until) Assert.Fail("it didn't arrive in time");
            await Task.Delay(20);
        }
    }

    private static T[] Seen<T>(List<T> list)
    {
        lock (list) return [.. list];
    }

    [Test]
    public void Only_this_machines_newer_notices_of_topics_for_peers_are_kept()
    {
        var topics = Topics();
        foreach (var topic in new[] { "sessions", "usage", "stats", "members", "ticket", "consents" })
            Assert.That(Take(topics, Notice(topic, 1)), Is.True, topic);
        Assert.That(Take(topics, Notice("settings", 1)), Is.False, "a topic that isn't for peers");
        Assert.That(Take(topics, Notice("usage", 5, machine: "two")), Is.False, "a peer's topic isn't passed on");
        Assert.That(Take(topics, Notice("usage", 1)), Is.False, "the same number again");
        Assert.That(Take(topics, Notice("usage", 1, epoch: "e2")), Is.True, "the daemon started again");
    }

    [Test]
    public async Task A_follower_gets_the_latest_of_each_topic_then_each_burst_as_one()
    {
        var topics = Topics(gatherMs: 300);
        Take(topics, Notice("usage", 1));
        Take(topics, Notice("usage", 2));
        Take(topics, Notice("ticket", 7, key: "M.ORCH-T1"));
        var sent = new List<string>();
        using var stop = new CancellationTokenSource();
        var following = topics.FollowAsync(notices =>
        {
            lock (sent) sent.Add(string.Join(',', notices.Select(n => $"{n.Topic}:{n.Seq}")));
            return Task.CompletedTask;
        }, stop.Token);
        Assert.That(Seen(sent), Is.EqualTo(new[] { "usage:2,ticket:7" }));

        Take(topics, Notice("ticket", 8));
        Take(topics, Notice("ticket", 9));
        await Until(() => Seen(sent).Length > 1);
        Assert.That(Seen(sent)[1], Is.EqualTo("ticket:9"));
        await stop.CancelAsync();
        await following.WaitAsync(Wait);
    }

    [Test]
    public void What_a_peer_sent_is_filed_under_its_own_name_and_only_topics_for_peers_are_taken()
    {
        var taken = PeerTopics.From("two", [Notice("usage", 3, machine: "hub"), Notice("settings", 1), Notice("ticket", 0), Notice("stats", 1, epoch: ""), null]);
        Assert.That(taken, Is.EqualTo(new[] { Notice("usage", 3, machine: "two") }));
        Assert.That(PeerTopics.From("two", null), Is.Empty);
    }

    [Test]
    public void A_ui_batch_is_no_topics_message_and_an_older_clients_hello_asks_for_none()
    {
        Assert.That(PeerTopics.Parse(PeerTopics.Write([Notice("usage", 3)])), Is.EqualTo(new[] { Notice("usage", 3) }));
        Assert.That(PeerTopics.Parse(MeshUiStreamWire.Write(new MeshUiStreamBatch { Epoch = 1 })), Is.Null);
        Assert.That(PeerTopics.Parse("not json"), Is.Null);
        Assert.That(MeshUiStreamWire.ParseHello("{\"epoch\":1,\"watermark\":2}")!.Topics, Is.False);
    }

    [Test]
    public void No_ui_sync_channel_and_so_no_topic_reaches_a_members_own_node() =>
        Assert.That(MemberNodeScope.AllowsChannel(ChannelKinds.UiSync), Is.False);

    [Test]
    public async Task Over_ui_sync_both_ends_get_the_others_topics_whatever_their_restore_epochs()
    {
        var (mine, theirs) = (Topics(), Topics("two"));
        Take(mine, Notice("usage", 4));
        Take(theirs, Notice("ticket", 9, machine: "two"));
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var dialledLink = dialled;
        await using var acceptedLink = accepted;
        var (onOne, onTwo) = (new List<string>(), new List<string>());
        static Action<string, IReadOnlyList<ChangeNotice?>> Into(List<string> list) =>
            (_, notices) => { lock (list) list.AddRange(notices.Select(n => $"{n!.Machine}:{n.Topic}:{n.Seq}")); };
        var other = new MeshUiReplica(null);
        other.Apply(new MeshUiState.Batch(5, 0, 0, []));
        using var syncTwo = new PeerReplicaSync(other, node: "two") { Topics = theirs };
        syncTwo.TopicsCame += Into(onTwo);
        var serving = new ChannelRegistry(ChannelOptions.Default);
        syncTwo.Register(serving);
        _ = serving.ServeAsync(accepted);
        using var syncOne = new PeerReplicaSync(new MeshUiReplica(null), node: "one") { Topics = mine };
        syncOne.TopicsCame += Into(onOne);
        _ = syncOne.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled);

        await Until(() => Seen(onOne).Length > 0 && Seen(onTwo).Length > 0);
        Assert.That(Seen(onOne), Is.EqualTo(new[] { "two:ticket:9" }));
        Assert.That(Seen(onTwo), Is.EqualTo(new[] { "one:usage:4" }));

        Take(theirs, Notice("ticket", 10, machine: "two"));
        await Until(() => Seen(onOne).Length > 1);
        Assert.That(Seen(onOne)[1], Is.EqualTo("two:ticket:10"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task The_ui_stream_sends_topics_only_when_asked_and_takes_the_clients(bool asks)
    {
        var topics = Topics();
        Take(topics, Notice("sessions", 2));
        var mirror = new MeshUiMirror();
        mirror.Take(new MeshUiStreamBatch { Epoch = 1 });
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var dialling = new TcpClient();
        var accepting = listener.AcceptTcpClientAsync();
        await dialling.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var accepted = await accepting;
        using var server = WebSocket.CreateFromStream(accepted.GetStream(), new WebSocketCreationOptions { IsServer = true });
        using var client = WebSocket.CreateFromStream(dialling.GetStream(), new WebSocketCreationOptions());
        var took = new List<string>();
        var serving = GatewayUiStream.ServeAsync(server, mirror, () => null, TimeSpan.FromMinutes(1), CancellationToken.None, topics,
            notices => { lock (took) took.AddRange(notices.Select(n => $"{n!.Topic}:{n.Seq}")); });

        using var limit = new CancellationTokenSource(Wait);
        Task Send(string text) => client.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, limit.Token);
        await Send(MeshUiStreamWire.Write(new MeshUiStreamHello { Topics = asks }));
        await Send(PeerTopics.Write([Notice("usage", 6, machine: "two")]));
        await Until(() => Seen(took).Length > 0);
        Assert.That(Seen(took), Is.EqualTo(new[] { "usage:6" }));

        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token);
        var got = new List<string>();
        var buffer = new byte[4096];
        while (await client.ReceiveAsync(buffer, limit.Token) is { MessageType: WebSocketMessageType.Text } message)
            got.Add(Encoding.UTF8.GetString(buffer, 0, message.Count));
        await serving.WaitAsync(Wait);
        Assert.That(got.Count(t => PeerTopics.Parse(t) is not null), Is.EqualTo(asks ? 1 : 0));
        Assert.That(got.Count(t => t.Contains("\"rows\"", StringComparison.Ordinal)), Is.EqualTo(1));
    }
}
