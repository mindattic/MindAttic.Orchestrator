using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3704: MeshUiReplica rows synced peer to peer on the ui-sync channel over an in-memory WSS link: both sides catch
/// up from each other's digest on connect, a row taken in later reaches the peer, a row delivered by both the peer and the shared
/// database's path is applied once, an equal revision leaves the held row (the replica's rule), and another epoch's rows are ignored.</summary>
public sealed class MeshPeerReplicaSyncTests
{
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
}
