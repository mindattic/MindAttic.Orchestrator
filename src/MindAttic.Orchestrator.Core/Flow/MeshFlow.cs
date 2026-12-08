using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Flow;

/// <summary>
/// A node's Flow counters for its mesh links and the channels on them (M.ORCH-T3931, docs/electron/flow.md section 1): a
/// <c>mesh</c> edge per peer, counting what the link's streams carry (one message per stream write or read), and a
/// <c>mesh-channel</c> edge per peer and channel kind, counting the channel's messages. A link or a channel takes its counter
/// once, when it comes up, and keeps it; a peer's counters outlive its link, so a redial goes on counting.
/// </summary>
public sealed class MeshFlow(FlowRegistry registry, string selfNodeId)
{
    public const string LinkKind = "mesh", ChannelKind = "mesh-channel";

    /// <summary>Where a node's Gateway answers <see cref="Report"/>, on loopback (M.ORCH-T4117).</summary>
    public const string Route = "/mesh/flow";

    /// <summary>One edge's totals and its rates over the last sample window.</summary>
    public sealed record Edge(string Id, long BytesSent, long BytesReceived, long MessagesSent, long MessagesReceived, long Errors,
        DateTimeOffset? LastActivity, double BytesSentPerSecond, double BytesReceivedPerSecond);

    /// <summary>One channel kind on a link.</summary>
    public sealed record Channel(string Kind, Edge Flow);

    /// <summary>One link: its peer, path kind (<see cref="MeshPaths.Kind"/>), carrier, round trip, counters and channels.</summary>
    public sealed record Link(string NodeId, string Path, string Carrier, double RttMs, bool Open, Edge Flow, IReadOnlyList<Channel> Channels);

    public FlowRegistry Registry => registry;

    public FlowCounter LinkTo(string peerNodeId) => registry.Counter(FlowEdgeId.Of(LinkKind, selfNodeId, peerNodeId));

    public FlowCounter ChannelTo(string peerNodeId, string kind) => registry.Counter(FlowEdgeId.Of(ChannelKind, selfNodeId, peerNodeId, kind));

    /// <summary>Samples the counters and reports each of <paramref name="links"/> with its channels.</summary>
    public IReadOnlyList<Link> Report(IEnumerable<IPeerLink> links)
    {
        registry.Sample();
        var counters = registry.Counters;
        return [.. links.Select(l =>
        {
            var m = l.Metrics;
            var prefix = FlowEdgeId.Of(ChannelKind, selfNodeId, l.PeerNodeId).Value + ":";
            return new Link(l.PeerNodeId, MeshPaths.Kind(m.Path), m.Carrier, m.Rtt.TotalMilliseconds, l.IsOpen, Of(LinkTo(l.PeerNodeId)),
                [.. counters.Where(c => c.Id.Value.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(c => new Channel(c.Id.Value[prefix.Length..], Of(c))).OrderBy(c => c.Kind, StringComparer.Ordinal)]);
        })];
    }

    internal static Edge Of(FlowCounter counter)
    {
        var t = counter.Totals;
        var r = counter.Rate;
        return new(counter.Id.Value, t.BytesSent, t.BytesReceived, t.MessagesSent, t.MessagesReceived, t.Errors, t.LastActivity, r.BytesSent, r.BytesReceived);
    }
}
