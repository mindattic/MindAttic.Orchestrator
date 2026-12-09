using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard.Flow;

/// <summary>
/// The edges this machine's Gateway counts, as the Flow slices show them (M.ORCH-T4430, docs/electron/flow.md section 5): a
/// <c>mesh</c> edge per link with its path kind and round trip and a <c>mesh-channel</c> edge per channel kind on it, read
/// from the Gateway's <c>GET /mesh/flow</c> on loopback (<see cref="MeshFlow.Report"/>). <see cref="Read"/> is called by
/// <see cref="FlowMetricsModel.Sample"/>, so only while someone watches; between reads <see cref="Rows"/> keeps the last
/// answer, and a read the Gateway doesn't answer leaves none. Byte rates are the Gateway's own, over the time since it was
/// last asked; message rates are worked out here from its totals.
/// </summary>
public sealed class GatewayFlow(Func<TimeSpan, IReadOnlyList<MeshFlow.Link>?> fetch, TimeProvider? clock = null)
{
    /// <summary>One edge: its id, a link's path kind (null for a channel) and its metrics.</summary>
    public sealed record Row(FlowEdgeId Id, string? Path, FlowEdgeMetrics Metrics);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<FlowEdgeId, (long Sent, long Received)> messages = [];
    private long readAt;
    private volatile IReadOnlyList<Row> rows = [];

    private static readonly Lazy<GatewayFlow> process = new(() => new(new LocalGateway().Fetch));

    /// <summary>This machine's own Gateway, asked with its owner key.</summary>
    public static GatewayFlow Process => process.Value;

    /// <summary>The edges of the last read; none before the first.</summary>
    public IReadOnlyList<Row> Rows => rows;

    /// <summary>Raised after each read, on the reader's thread.</summary>
    public event Action? Changed;

    /// <summary>Asks the Gateway, which has <paramref name="timeout"/> to answer. One caller at a time.</summary>
    public void Read(TimeSpan timeout)
    {
        var links = fetch(timeout) ?? [];
        var now = clock.GetTimestamp();
        var seconds = readAt == 0 ? 0 : clock.GetElapsedTime(readAt, now).TotalSeconds;
        readAt = now;

        var read = new List<Row>();
        foreach (var link in links)
        {
            if (Self(link) is not { } self) continue;
            read.Add(Of(FlowEdgeId.Of(MeshFlow.LinkKind, self, link.NodeId), link.Path, link.Flow, link.Open ? link.RttMs : null, seconds));
            foreach (var channel in link.Channels)
                read.Add(Of(FlowEdgeId.Of(MeshFlow.ChannelKind, self, link.NodeId, channel.Kind), null, channel.Flow, null, seconds));
        }
        foreach (var gone in messages.Keys.Except(read.Select(r => r.Id)).ToList()) messages.Remove(gone);
        rows = read;
        Changed?.Invoke();
    }

    private Row Of(FlowEdgeId id, string? path, MeshFlow.Edge edge, double? roundTripMs, double seconds)
    {
        var known = messages.TryGetValue(id, out var last) && seconds > 0;
        messages[id] = (edge.MessagesSent, edge.MessagesReceived);
        return new(id, path, new(edge.BytesSentPerSecond, edge.BytesReceivedPerSecond,
            known ? Math.Max(0, edge.MessagesSent - last.Sent) / seconds : 0,
            known ? Math.Max(0, edge.MessagesReceived - last.Received) / seconds : 0,
            null, edge.LastActivity?.UtcDateTime.ToString("O"), edge.Errors, roundTripMs));
    }

    /// <summary>The node id the Gateway counts <paramref name="link"/> from, out of its edge id
    /// (<c>mesh:&lt;self&gt;&gt;&lt;peer&gt;</c>); null when the id isn't that.</summary>
    private static string? Self(MeshFlow.Link link)
    {
        string id = link.Flow.Id, start = MeshFlow.LinkKind + ":", end = ">" + link.NodeId;
        return id.Length > start.Length + end.Length && id.StartsWith(start, StringComparison.Ordinal) && id.EndsWith(end, StringComparison.Ordinal)
            ? id[start.Length..^end.Length]
            : null;
    }

    /// <summary>This machine's Gateway, found again when the one last asked is gone.</summary>
    private sealed class LocalGateway
    {
        private GatewayClient? client;

        public IReadOnlyList<MeshFlow.Link>? Fetch(TimeSpan timeout)
        {
            try
            {
                var running = Term.TermGateway.Running();
                if (client is not null && (running is null || client.Remote.CertSha256 != running.CertSha256 || !client.Remote.Url.EndsWith(":" + running.Port, StringComparison.Ordinal)))
                {
                    client.Dispose();
                    client = null;
                }
                if (client is null && running is not null && GatewayClient.LocalRemote() is { } remote) client = new(remote);
                return client?.MeshFlowAsync(timeout, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                return null;
            }
        }
    }
}
