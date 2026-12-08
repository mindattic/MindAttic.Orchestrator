using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3704: MeshUiReplica rows synced peer to peer on the ui-sync channel over an in-memory WSS link: both sides catch
/// up from each other's digest on connect, a row taken in later reaches the peer, a row delivered by both the peer and the shared
/// database's path is applied once, an equal revision leaves the held row (the replica's rule), and another epoch's rows are ignored.
/// M.ORCH-T3802: hosted as the Gateway hosts it (attached to two link managers, each replica on its node's kept copy), a row one
/// node's dashboard keeps reaches the other's kept copy after both move to a new epoch one after the other; the two settings reach
/// the Gateway as --mesh-* arguments.</summary>
public sealed class MeshPeerReplicaSyncTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private const string KeyA = "banner/peer-sync", KeyB = "presence/peer-sync";

    private static MeshUiState.Row Row(string key, string value, long rev, string by = "desk") =>
        new(MeshUiState.OwnerScope, key, value, false, rev, Guid.NewGuid(), by, null, DateTime.UtcNow);

    private static MeshUiReplica Replica(long epoch, params MeshUiState.Row[] rows)
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(new MeshUiState.Batch(epoch, 0, rows.Length == 0 ? 0 : rows.Max(r => r.Rev), rows));
        return replica;
    }

    private static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow + Wait;
        while (!done())
        {
            if (DateTime.UtcNow > until) Assert.Fail("the replicas didn't converge in time");
            await Task.Delay(20);
        }
    }

    private static async Task<(PeerReplicaSync One, PeerReplicaSync Two, IAsyncDisposable[] Links)> Connect(MeshUiReplica one, MeshUiReplica two)
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        var serving = new ChannelRegistry(ChannelOptions.Default);
        var syncTwo = new PeerReplicaSync(two);
        syncTwo.Register(serving);
        _ = serving.ServeAsync(accepted);
        var syncOne = new PeerReplicaSync(one);
        _ = syncOne.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled);
        return (syncOne, syncTwo, [dialled, accepted]);
    }

    private static string? ValueOf(MeshUiReplica replica, string key) => replica.Value(key);

    [Test]
    public void TestKeys_AreShared() => Assert.That(MeshUiKeys.IsShared(KeyA) && MeshUiKeys.IsShared(KeyB), Is.True);

    [Test]
    public async Task Connect_BothSidesCatchUpFromTheirDigests()
    {
        var one = Replica(1, Row(KeyA, "\"a-new\"", 7), Row(KeyB, "\"b-old\"", 2));
        var two = Replica(1, Row(KeyA, "\"a-old\"", 3), Row(KeyB, "\"b-new\"", 9));
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            await Until(() => ValueOf(one, KeyB) == "\"b-new\"" && ValueOf(two, KeyA) == "\"a-new\"");
            Assert.That(ValueOf(one, KeyA), Is.EqualTo("\"a-new\""));
            Assert.That(ValueOf(two, KeyB), Is.EqualTo("\"b-new\""));
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task Incremental_ARowTakenInLaterReachesThePeerOnce_EvenWhenTheSqlPathDeliversItToo()
    {
        var one = Replica(4);
        var two = Replica(4);
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            var changes = 0;
            two.Changed += (_, c) => { if (c.Key == KeyA) Interlocked.Increment(ref changes); };
            await Task.Delay(200);
            var row = Row(KeyA, "\"x\"", 11);
            one.Apply(row);
            await Until(() => ValueOf(two, KeyA) == "\"x\"");
            Assert.That(two.Apply(row), Is.Empty, "the same row from the shared database changes nothing");
            await Task.Delay(200);
            Assert.That(changes, Is.EqualTo(1));
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public void TieBreak_AnEqualRevisionLeavesTheHeldRow()
    {
        var replica = Replica(1, Row(KeyA, "\"held\"", 5, "desk"));
        Assert.That(replica.Apply(Row(KeyA, "\"other\"", 5, "laptop")), Is.Empty);
        Assert.That(replica.Value(KeyA), Is.EqualTo("\"held\""));
        replica.Apply(Row(KeyA, "\"newer\"", 6, "laptop"));
        Assert.That(replica.Value(KeyA), Is.EqualTo("\"newer\""));
    }

    [Test]
    public async Task AnotherEpochsRowsAreIgnored()
    {
        var one = Replica(2, Row(KeyA, "\"epoch-two\"", 40));
        var two = Replica(3);
        var (s1, s2, links) = await Connect(one, two);
        try
        {
            one.Apply(Row(KeyA, "\"later\"", 41));
            await Task.Delay(500);
            Assert.That(two.Get(KeyA), Is.Null);
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task Hosted_ARowOneNodeKeepsReachesTheOthersKeptCopy_AfterBothMoveToANewEpoch()
    {
        var root = MeshChannelTests.Root();
        var (selfOne, selfTwo) = (MeshChannelTests.Node(root), MeshChannelTests.Node(root));
        var (storeOne, storeTwo) = (new JsonStore(temps.New()), new JsonStore(temps.New()));
        var options = new UiSyncOptions(500, TimeSpan.FromMilliseconds(100));
        var (hostedOne, hostedTwo) = (new MeshUiReplica(storeOne), new MeshUiReplica(storeTwo));
        await using var one = new PeerConnectionManager(selfOne, PeerLinkOptions.Default);
        await using var two = new PeerConnectionManager(selfTwo, PeerLinkOptions.Default);
        using var syncOne = new PeerReplicaSync(hostedOne, options);
        using var syncTwo = new PeerReplicaSync(hostedTwo, options);
        syncOne.Attach(one);
        syncTwo.Attach(two);
        Assert.That(one.Channels.Serves(ChannelKinds.UiSync) && two.Channels.Serves(ChannelKinds.UiSync), Is.True);

        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default, selfOne, selfTwo);
        one.Adopt(dialled);
        two.Adopt(accepted);
        await Task.Delay(300);

        new MeshUiReplica(storeOne).Apply(new MeshUiState.Batch(5, 0, 12, [Row(KeyA, "\"hosted\"", 12)]));
        await Until(() => hostedOne.Epoch == 5 && hostedOne.Value(KeyA) == "\"hosted\"");
        await Task.Delay(300);
        Assert.That(hostedTwo.Get(KeyA), Is.Null, "the other node is still on its old epoch");

        new MeshUiReplica(storeTwo).Apply(new MeshUiState.Batch(5, 0, 0, []));
        await Until(() => new MeshUiReplica(storeTwo).Value(KeyA) == "\"hosted\"");
        Assert.That(hostedTwo.Epoch, Is.EqualTo(5));
    }

    [Test]
    public void TheDaemonPassesUiSyncSettingsToTheGateway()
    {
        var sync = UiSyncOptions.From(new OrchestratorSettings { MeshUiPeerBatchRows = 64, MeshUiPeerSyncMs = 250 });
        Assert.That(new GatewaySettings().Arguments(), Has.No.Member("--mesh-ui-peer-batch-rows"));
        Assert.That(new GatewaySettings { MeshUiSync = UiSyncOptions.Default }.Arguments(), Has.No.Member("--mesh-ui-peer-sync-ms"));
        var options = GatewayOptions.Parse(new GatewaySettings { MeshUiSync = sync }.Arguments(), out var error);
        Assert.That(error, Is.Empty);
        Assert.That(options!.MeshUiSync, Is.EqualTo(sync));
        Assert.That(GatewayOptions.Parse([], out _)!.MeshUiSync, Is.EqualTo(UiSyncOptions.Default));
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-peer-batch-rows", "0"], out _), Is.Null);
        Assert.That(GatewayOptions.Parse(["serve", "--mesh-ui-peer-sync-ms", "often"], out _), Is.Null);
    }
}
