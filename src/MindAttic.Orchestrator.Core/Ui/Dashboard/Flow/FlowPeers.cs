using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard.Flow;

/// <summary>A node's Flow summary as it publishes it to its peers (M.ORCH-T3963, docs/electron/flow.md section 5): the nodes and
/// edges it owns, ids and counts only, its metrics while it samples them (null otherwise), when it was measured, how often it
/// measures and how old it was when sent (the sender's clock, so the receiver never compares two clocks).</summary>
public sealed record FlowSummary(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("nodeId")] string NodeId,
    [property: JsonPropertyName("nodes")] IReadOnlyList<FlowNode> Nodes,
    [property: JsonPropertyName("edges")] IReadOnlyList<FlowEdge> Edges,
    [property: JsonPropertyName("metrics")] IReadOnlyDictionary<string, FlowEdgeMetrics>? Metrics,
    [property: JsonPropertyName("measuredUtc")] DateTime MeasuredUtc,
    [property: JsonPropertyName("intervalSeconds")] int IntervalSeconds,
    [property: JsonPropertyName("ageSeconds")] int AgeSeconds = 0)
{
    /// <summary>The version of the payload.</summary>
    public const int Version = 1;

    /// <summary>This summary as it goes on the wire at <paramref name="nowUtc"/>: its age then.</summary>
    public FlowSummary Sent(DateTime nowUtc) => this with { AgeSeconds = Math.Max(0, (int)(nowUtc - MeasuredUtc).TotalSeconds) };
}

/// <summary>A peer's summary and when this machine received it.</summary>
public sealed record FlowPeer(string NodeId, FlowSummary Summary, DateTime ReceivedUtc)
{
    /// <summary>The summary's age at <paramref name="nowUtc"/>: its age when sent plus the time since it arrived.</summary>
    public TimeSpan Age(DateTime nowUtc) => TimeSpan.FromSeconds(Summary.AgeSeconds) + (nowUtc > ReceivedUtc ? nowUtc - ReceivedUtc : TimeSpan.Zero);

    /// <summary>True once <see cref="FlowPeers.StaleWindows"/> of the peer's own interval passed with no newer summary.</summary>
    public bool Stale(DateTime nowUtc) => Age(nowUtc) > TimeSpan.FromSeconds(Math.Max(1, Summary.IntervalSeconds) * FlowPeers.StaleWindows);
}

/// <summary>
/// One Flow tab over the whole mesh (M.ORCH-T3963), pure: <see cref="Own"/> is what this node publishes of its own slices, and
/// <see cref="Topology"/> and <see cref="Metrics"/> join its slices with its peers' summaries. Ids carry their node
/// (<c>p:&lt;node&gt;:...</c>), so peers' rows never clash with each other; on a duplicate this node's own row wins, as
/// <see cref="DaemonFlow"/>'s join keeps UiHost's. A stale peer keeps its nodes and edges, so it is still drawn, but its metrics
/// are dropped (unknown, not zero) and its machine is in <see cref="Stale"/>, so it shows as stale, not healthy.
/// </summary>
public static class FlowPeers
{
    /// <summary>How many of a peer's intervals may pass with no summary before it is stale.</summary>
    public const int StaleWindows = 3;

    private const string Machine = "m:";

    /// <summary>The rows of <paramref name="topology"/> and <paramref name="metrics"/> that <paramref name="nodeId"/> owns: its
    /// machine, the nodes on it, and the edges that start on it.</summary>
    public static FlowSummary Own(string nodeId, FlowTopologySlice topology, FlowMetricsSlice? metrics, int intervalSeconds, DateTime nowUtc)
    {
        var machine = Machine + nodeId;
        bool Mine(string id) => id == machine || FlowTopologyModel.NodeOf(id).Machine == machine;
        var edges = topology.Edges.Where(e => Mine(e.From)).ToList();
        var nodes = topology.Nodes.Where(n => Mine(n.Id)).ToList();
        var ids = edges.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        return new(FlowSummary.Version, nodeId, nodes, edges,
            metrics is null ? null : metrics.Edges.Where(m => ids.Contains(m.Key)).ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal),
            nowUtc, Math.Max(1, intervalSeconds));
    }

    /// <summary><paramref name="self"/> with each peer's nodes and edges added, each id once, this node's row first, in id order.</summary>
    public static FlowTopologySlice Topology(FlowTopologySlice self, IEnumerable<FlowPeer> peers)
    {
        var nodes = new SortedDictionary<string, FlowNode>(StringComparer.Ordinal);
        var edges = new SortedDictionary<string, FlowEdge>(StringComparer.Ordinal);
        foreach (var node in self.Nodes) nodes[node.Id] = node;
        foreach (var edge in self.Edges) edges[edge.Id] = edge;
        foreach (var peer in peers.Where(p => p.Summary.V == FlowSummary.Version))
        {
            nodes.TryAdd(Machine + peer.NodeId, FlowTopologyModel.NodeOf(Machine + peer.NodeId));
            foreach (var node in peer.Summary.Nodes) nodes.TryAdd(node.Id, node);
            foreach (var edge in peer.Summary.Edges) edges.TryAdd(edge.Id, edge);
        }
        return new([.. nodes.Values], [.. edges.Values]);
    }

    /// <summary><paramref name="self"/> with the metrics of each peer not stale at <paramref name="nowUtc"/> added; this node's
    /// row wins on a duplicate.</summary>
    public static FlowMetricsSlice Metrics(FlowMetricsSlice self, IEnumerable<FlowPeer> peers, DateTime nowUtc)
    {
        var edges = new Dictionary<string, FlowEdgeMetrics>(self.Edges, StringComparer.Ordinal);
        foreach (var peer in peers.Where(p => p.Summary.V == FlowSummary.Version && !p.Stale(nowUtc)))
            foreach (var (id, row) in peer.Summary.Metrics ?? new Dictionary<string, FlowEdgeMetrics>()) edges.TryAdd(id, row);
        return new(self.At, edges);
    }

    /// <summary>The machine node ids (<c>m:&lt;nodeId&gt;</c>) of the peers stale at <paramref name="nowUtc"/>, in id order.</summary>
    public static IReadOnlyList<string> Stale(IEnumerable<FlowPeer> peers, DateTime nowUtc) =>
        [.. peers.Where(p => p.Stale(nowUtc)).Select(p => Machine + p.NodeId).Distinct().Order(StringComparer.Ordinal)];
}
