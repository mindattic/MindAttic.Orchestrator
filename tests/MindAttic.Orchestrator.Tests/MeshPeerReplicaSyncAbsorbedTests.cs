using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4209: PeerReplicaSync says when a peer's message over ui-sync changed what its replica holds (Absorbed), which
/// the Gateway turns into a mesh-ui hint on this machine's bus: once for an edit made without the store (replica.sync = peer),
/// with no revision, once for a row the store numbered, with its revision, and never for this machine's own edit or a message
/// that changes nothing.</summary>
public sealed class MeshPeerReplicaSyncAbsorbedTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private const string KeyA = "banner/peer-sync";

    private static MeshUiState.Row Row(string key, string value, long rev) =>
        new(MeshUiState.OwnerScope, key, value, false, rev, Guid.NewGuid(), "desk", null, DateTime.UtcNow);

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

    /// <summary>Two syncs over an in-memory link, as MeshPeerReplicaSyncTests connects them, each listing what it absorbed.</summary>
    private static async Task<(PeerReplicaSync One, PeerReplicaSync Two, List<(long? Rev, long Epoch)> OnOne, List<(long? Rev, long Epoch)> OnTwo, IAsyncDisposable[] Links)>
        Connect(MeshUiReplica one, MeshUiReplica two, UiSyncOptions options)
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        var serving = new ChannelRegistry(ChannelOptions.Default);
        var (onOne, onTwo) = (new List<(long?, long)>(), new List<(long?, long)>());
        var syncTwo = new PeerReplicaSync(two, options, node: "two");
        syncTwo.Absorbed += (rev, epoch) => { lock (onTwo) onTwo.Add((rev, epoch)); };
        syncTwo.Register(serving);
        _ = serving.ServeAsync(accepted);
        var syncOne = new PeerReplicaSync(one, options, node: "one");
        syncOne.Absorbed += (rev, epoch) => { lock (onOne) onOne.Add((rev, epoch)); };
        _ = syncOne.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled);
        return (syncOne, syncTwo, onOne, onTwo, [dialled, accepted]);
    }

    private static (long? Rev, long Epoch)[] Seen(List<(long? Rev, long Epoch)> list)
    {
        lock (list) return [.. list];
    }

    [Test]
    public async Task PeerMode_AnEditTakenFromAPeerIsAbsorbedOnce_WithNoRevision_AndNotOnTheNodeThatMadeIt()
    {
        var one = Replica(3, Row(KeyA, "\"stored\"", 2));
        var two = Replica(3, Row(KeyA, "\"stored\"", 2));
        var (s1, s2, onOne, onTwo, links) = await Connect(one, two, UiSyncOptions.Default with { Mode = ReplicaSyncChoice.Peer });
        try
        {
            await Task.Delay(200);
            Assert.That(Seen(onOne), Is.Empty, "replicas that agree absorb nothing on connect");
            Assert.That(Seen(onTwo), Is.Empty);

            one.Edit(KeyA, "\"peer\"");
            await Until(() => two.Value(KeyA) == "\"peer\"");
            await Until(() => Seen(onTwo).Length > 0);
            await Task.Delay(200);
            Assert.That(Seen(onTwo), Is.EqualTo(new (long?, long)[] { (null, 3) }), "an edit the store never numbered names no revision");
            Assert.That(Seen(onOne), Is.Empty, "the node that made the edit isn't hinted of it");
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }

    [Test]
    public async Task ARowTakenFromAPeerIsAbsorbedWithItsRevision()
    {
        var one = Replica(1, Row(KeyA, "\"new\"", 7));
        var two = Replica(1, Row(KeyA, "\"old\"", 3));
        var (s1, s2, onOne, onTwo, links) = await Connect(one, two, UiSyncOptions.Default);
        try
        {
            await Until(() => two.Value(KeyA) == "\"new\"");
            await Until(() => Seen(onTwo).Length > 0);
            Assert.That(Seen(onTwo), Is.EqualTo(new (long?, long)[] { (7, 1) }));
            Assert.That(Seen(onOne), Is.Empty, "the node whose row was newer took nothing");
        }
        finally
        {
            s1.Dispose();
            s2.Dispose();
            foreach (var link in links) await link.DisposeAsync();
        }
    }
}
