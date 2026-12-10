using System.Text.Json;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3963: each node's Flow summary joined with its own slices, its own rows winning on a duplicate, and a stale
/// peer drawn but listed as stale with no metrics.</summary>
public sealed class FlowPeersTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static FlowEdgeMetrics Rate(double sent) => new(sent, 0, 0, 0, null, null, 0, null);

    private static FlowTopologySlice Slice(string node, string session) => new(
        [FlowTopologyModel.NodeOf("m:" + node), FlowTopologyModel.NodeOf($"p:{node}:uihost"), FlowTopologyModel.NodeOf($"p:{node}:term:{session}")],
        [new($"term-pipe:p:{node}:uihost>p:{node}:term:{session}", "term-pipe", $"p:{node}:uihost", $"p:{node}:term:{session}", null, null),
         new($"mesh:{node}>other", "mesh", "m:" + node, "m:other", null, "lan")]);

    private static FlowPeer Peer(string node, DateTime received, int interval = 1)
    {
        var topology = Slice(node, "s1");
        var metrics = new FlowMetricsSlice(null, topology.Edges.ToDictionary(e => e.Id, _ => Rate(5)));
        return new(node, FlowPeers.Own(node, topology, metrics, interval, received), received);
    }

    [Test]
    public void Own_PublishesOnlyThisNodesRows()
    {
        var mixed = FlowPeers.Topology(Slice("a", "s1"), [Peer("b", Now)]);
        var own = FlowPeers.Own("a", mixed, null, 1, Now);
        Assert.That(own.Nodes.Select(n => n.Id), Has.All.Contains(":a"));
        Assert.That(own.Edges.Select(e => e.From), Has.All.Contains("a"));
        Assert.That(own.Metrics, Is.Null, "no metrics while this node doesn't sample them");
    }

    [Test]
    public void Topology_JoinsPeers_AndThisNodesRowWins()
    {
        var self = Slice("a", "s1");
        var peer = Peer("b", Now);
        var clash = peer with { Summary = peer.Summary with { Edges = [.. peer.Summary.Edges, self.Edges[0] with { Path = "relay" }] } };

        var merged = FlowPeers.Topology(self, [clash]);

        Assert.That(merged.Nodes.Select(n => n.Id), Does.Contain("m:b").And.Contain("p:b:uihost").And.Contain("p:a:uihost"));
        Assert.That(merged.Edges.Count(e => e.Id == self.Edges[0].Id), Is.EqualTo(1));
        Assert.That(merged.Edges.Single(e => e.Id == self.Edges[0].Id).Path, Is.Null, "this node's own row wins");
        Assert.That(merged.Edges.Select(e => e.Id), Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Metrics_DropAStalePeer_WhichShowsAsStale()
    {
        var self = new FlowMetricsSlice("now", new Dictionary<string, FlowEdgeMetrics> { ["mesh:a>other"] = Rate(1) });
        var fresh = Peer("b", Now.AddSeconds(-1));
        var stale = Peer("c", Now.AddSeconds(-10));

        var merged = FlowPeers.Metrics(self, [fresh, stale], Now);

        Assert.That(merged.Edges.Keys, Does.Contain("mesh:b>other"));
        Assert.That(merged.Edges.Keys, Has.None.Contains("p:c:"), "a stale peer's metrics are unknown, not its last");
        Assert.That(FlowPeers.Stale([fresh, stale], Now), Is.EqualTo(new[] { "m:c" }));
        Assert.That(FlowPeers.Topology(Slice("a", "s1"), [stale]).Nodes.Select(n => n.Id), Does.Contain("p:c:uihost"), "still drawn");
    }

    [Test]
    public void Summary_RoundTripsAsJson_WithItsAgeWhenSent()
    {
        var sent = Peer("b", Now).Summary.Sent(Now.AddSeconds(4));
        var back = JsonSerializer.Deserialize<FlowSummary>(JsonSerializer.Serialize(sent))!;
        Assert.That(back.AgeSeconds, Is.EqualTo(4));
        Assert.That(back.Edges.Select(e => e.Id), Is.EqualTo(sent.Edges.Select(e => e.Id)));
        Assert.That(back.Metrics!.Keys, Is.EquivalentTo(sent.Metrics!.Keys));
        Assert.That(new FlowPeer("b", back, Now).Stale(Now), Is.False);
    }
}
