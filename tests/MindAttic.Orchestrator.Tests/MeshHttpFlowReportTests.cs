using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The peers reached at their gateway address are reported beside the links at GET /mesh/flow (M.ORCH-T4229): each
/// Tailscale edge of this node as a link with its path, its last connection's round trip and its counters.</summary>
[TestFixture]
[NonParallelizable]
public sealed class MeshHttpFlowReportTests
{
    [Test]
    public void Each_tailscale_edge_of_this_node_is_a_link_with_its_path_and_round_trip()
    {
        var registry = new FlowRegistry(FlowOptions.Default);
        MeshHttpFlow.Use(registry, "one");
        var two = MeshHttpFlow.To("two")!;
        two.Sent(10);
        two.Received(4);
        two.ReportRoundTrip(TimeSpan.FromMilliseconds(5));
        MeshHttpFlow.To("Alpha");
        registry.Counter(FlowEdgeId.Of(MeshFlow.LinkKind, "one", "node-x"));
        registry.Counter(MeshHttpFlow.EdgeOf("other", "two"));

        var links = MeshHttpFlow.Report();

        Assert.Multiple(() =>
        {
            Assert.That(links.Select(l => l.NodeId), Is.EqualTo(new[] { "Alpha", "two" }));
            Assert.That(links.Select(l => (l.Path, l.Carrier)), Is.All.EqualTo((MeshPaths.Tailscale, MeshHttpFlow.Carrier)));
            Assert.That((links[0].Open, links[0].RttMs), Is.EqualTo((false, 0d)));
            Assert.That((links[1].Open, links[1].RttMs), Is.EqualTo((true, 5d)));
            Assert.That((links[1].Flow.Id, links[1].Flow.BytesSent, links[1].Flow.BytesReceived), Is.EqualTo(("mesh:one>two:tailscale", 10L, 4L)));
            Assert.That(links[1].Channels, Is.Empty);
        });
    }
}
