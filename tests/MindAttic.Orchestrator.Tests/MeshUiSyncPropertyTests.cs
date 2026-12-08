using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3916: three nodes' MeshUiReplicas linked in a line (A-B, B-C) by PeerReplicaSync over in-memory WSS pairs, so
/// rows and edits relay through B. A seeded run of store rows reaching one node, HLC peer edits made on any node, and links dropped
/// and brought back leaves every node showing the same rows, and the same as one replica fed every store row through
/// Apply(Batch) and every edit through Apply(PeerEdit), whatever order they arrived in, without any CatchUp. Ties: an equal
/// revision keeps the held row (MeshPeerReplicaSyncTests), an equal HLC goes to the higher NodeId. M.ORCH-T4007: a store row reaching B under a peer edit B
/// shows still goes on to C at once.</summary>
public sealed class MeshUiSyncPropertyTests
{
    private const long Epoch = 7;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly string[] Keys = [.. Enumerable.Range(0, 12).Select(i => $"banner/property-{i:D2}")];

    private sealed class Link(PeerReplicaSync dialler, PeerReplicaSync acceptor, PeerLinkSecurity one, PeerLinkSecurity two)
    {
        private IAsyncDisposable[]? up;

        public bool Up => up is not null;

        public async Task ConnectAsync()
        {
            var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default, one, two);
            var serving = new ChannelRegistry(ChannelOptions.Default);
            acceptor.Register(serving);
            _ = serving.ServeAsync(accepted);
            _ = dialler.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled);
            up = [dialled, accepted];
        }

        public async Task DropAsync()
        {
            foreach (var link in up ?? []) await link.DisposeAsync();
            up = null;
        }
    }

    [TestCase(3916)]
    [TestCase(20261207)]
    public async Task RandomWritesAndPartitions_ConvergeToTheStoresResult(int seed)
    {
        var random = new Random(seed);
        var root = MeshChannelTests.Root();
        var security = new[] { MeshChannelTests.Node(root), MeshChannelTests.Node(root), MeshChannelTests.Node(root) };
        var nodes = new[] { Replica(), Replica(), Replica() };
        var options = UiSyncOptions.Default with { Mode = ReplicaSyncChoice.Peer, Fanout = 3, LeafKeys = 2 };
        var syncs = new[] { new PeerReplicaSync(nodes[0], options, node: "a"), new PeerReplicaSync(nodes[1], options, node: "b"), new PeerReplicaSync(nodes[2], options, node: "c") };
        var links = new[] { new Link(syncs[0], syncs[1], security[0], security[1]), new Link(syncs[1], syncs[2], security[1], security[2]) };
        var storeRows = new List<MeshUiState.Row>();
        var edits = new List<PeerEdit>();
        long rev = 0;
        try
        {
            foreach (var link in links) await link.ConnectAsync();
            for (var step = 0; step < 150; step++)
            {
                var node = random.Next(3);
                var key = Keys[random.Next(Keys.Length)];
                switch (random.Next(100))
                {
                    case < 40:
                        var row = new MeshUiState.Row(MeshUiState.OwnerScope, key, $"\"store-{step}\"", false, ++rev, Guid.NewGuid(), $"node{node}", null, DateTime.UnixEpoch.AddSeconds(step));
                        storeRows.Add(row);
                        nodes[node].Apply(row);
                        break;
                    case < 85:
                        var op = nodes[node].Edit(key, random.Next(10) == 0 ? null : $"\"edit-{step}\"");
                        if (nodes[node].PeerEdits.FirstOrDefault(e => e.OpId == op.OpId) is { } edit) edits.Add(edit);
                        break;
                    default:
                        var which = links[random.Next(links.Length)];
                        if (which.Up) await which.DropAsync();
                        else await which.ConnectAsync();
                        break;
                }
                if (random.Next(4) == 0) await Task.Delay(random.Next(1, 15));
            }
            foreach (var link in links.Where(l => !l.Up)) await link.ConnectAsync();

            var expected = Replica();
            expected.Apply(new MeshUiState.Batch(Epoch, 0, rev, storeRows));
            foreach (var edit in edits) expected.Apply(edit);
            var shown = expected.Rows;

            var until = DateTime.UtcNow + Wait;
            while (!nodes.All(n => Same(n.Rows, shown)))
            {
                if (DateTime.UtcNow > until)
                    Assert.Fail($"seed {seed}: the nodes didn't converge; differing keys {string.Join(", ", Keys.Where(k => nodes.Any(n => !Equals(n.Rows.GetValueOrDefault(k), shown.GetValueOrDefault(k)))))}");
                await Task.Delay(100);
            }
            Assert.That(nodes.Select(n => n.Outbox.Count), Is.All.EqualTo(0), "with peer every edit left the outbox once stamped");
        }
        finally
        {
            foreach (var link in links) await link.DropAsync();
            foreach (var sync in syncs) sync.Dispose();
        }
    }

    [Test]
    public async Task AStoreRowUnderAShownPeerEdit_GoesOnToTheNextNode()
    {
        var root = MeshChannelTests.Root();
        var security = new[] { MeshChannelTests.Node(root), MeshChannelTests.Node(root), MeshChannelTests.Node(root) };
        var nodes = new[] { Replica(), Replica(), Replica() };
        var options = UiSyncOptions.Default with { Mode = ReplicaSyncChoice.Peer };
        var syncs = new[] { new PeerReplicaSync(nodes[0], options, node: "a"), new PeerReplicaSync(nodes[1], options, node: "b"), new PeerReplicaSync(nodes[2], options, node: "c") };
        var links = new[] { new Link(syncs[0], syncs[1], security[0], security[1]), new Link(syncs[1], syncs[2], security[1], security[2]) };
        try
        {
            foreach (var link in links) await link.ConnectAsync();
            await Task.Delay(300);
            nodes[1].Apply(new PeerEdit(Keys[0], "\"edit\"", 5, "b", new Hlc(100, 0, "b"), Guid.NewGuid(), DateTime.UnixEpoch));
            var row = new MeshUiState.Row(MeshUiState.OwnerScope, Keys[0], "\"store\"", false, 3, Guid.NewGuid(), "desk", null, DateTime.UnixEpoch);
            nodes[1].Apply(row);
            Assert.That(nodes[1].Value(Keys[0]), Is.EqualTo("\"edit\""), "the peer edit still shows on B");
            var until = DateTime.UtcNow + Wait;
            while (!nodes.All(n => n.Dump().Rows.Any(r => r.Key == row.Key && r.Rev == row.Rev)))
            {
                if (DateTime.UtcNow > until) Assert.Fail("the row didn't reach A and C without a CatchUp");
                await Task.Delay(20);
            }
        }
        finally
        {
            foreach (var link in links) await link.DropAsync();
            foreach (var sync in syncs) sync.Dispose();
        }
    }

    [Test]
    public void AnEqualHlc_GoesToTheHigherNodeId_InEitherOrder()
    {
        PeerEdit Edit(string node, string value) => new(Keys[0], value, 1, node, new Hlc(100, 0, node), Guid.NewGuid(), DateTime.UnixEpoch);
        var (fromA, fromB) = (Edit("a", "\"a\""), Edit("b", "\"b\""));
        var one = Replica();
        var two = Replica();
        one.Apply(fromA);
        one.Apply(fromB);
        two.Apply(fromB);
        two.Apply(fromA);
        Assert.That((one.Value(Keys[0]), two.Value(Keys[0])), Is.EqualTo(("\"b\"", "\"b\"")));
    }

    [Test]
    public void AnEditTheStorePassed_DoesntHideALowerHlcItStillLeavesStanding()
    {
        PeerEdit Edit(long baseRev, long wall, string value) => new(Keys[0], value, baseRev, "n", new Hlc(wall, 0, "n"), Guid.NewGuid(), DateTime.UnixEpoch);
        var (high, low) = (Edit(1, 20, "\"high on rev 1\""), Edit(3, 10, "\"low on rev 3\""));
        var row = new MeshUiState.Row(MeshUiState.OwnerScope, Keys[0], "\"store\"", false, 3, Guid.NewGuid(), "desk", null, DateTime.UnixEpoch);
        var one = Replica();
        one.Apply(high);
        one.Apply(low);
        one.Apply(row);
        var two = Replica();
        two.Apply(row);
        two.Apply(high);
        two.Apply(low);
        Assert.That((one.Value(Keys[0]), two.Value(Keys[0])), Is.EqualTo(("\"low on rev 3\"", "\"low on rev 3\"")));
    }

    private static MeshUiReplica Replica()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(new MeshUiState.Batch(Epoch, 0, 0, []));
        return replica;
    }

    private static bool Same(IReadOnlyDictionary<string, MeshUiState.Row> a, IReadOnlyDictionary<string, MeshUiState.Row> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var row) && Equals(row, p.Value));
}
