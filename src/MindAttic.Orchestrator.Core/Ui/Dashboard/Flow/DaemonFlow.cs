using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard.Flow;

/// <summary>
/// The edges this machine's daemon counts, as the Flow slices show them (M.ORCH-T4487, docs/electron/flow.md section 5): its
/// <c>bus</c> and <c>sql</c> edges, each hosted CLI's <c>cli</c> and <c>viewer</c> edges (<see cref="TermFlow"/>) and its
/// <c>mesh</c> edges over Tailscale (<see cref="MeshHttpFlow"/>), asked over the app bus, the current user's own pipes on this
/// machine: <see cref="Read"/> writes a <see cref="AskKind"/> to the daemon's inbox, the hub samples its registry and answers
/// on the status stream with a <see cref="ReportKind"/> (<see cref="Answer"/>), not kept, which <see cref="Take"/> reads.
/// <see cref="Read"/> is called by <see cref="FlowMetricsModel.Sample"/>, so the daemon samples only while someone watches;
/// <see cref="Rows"/> is the last answer, and none once the daemon hasn't answered for <see cref="StaleWindows"/> reads.
/// </summary>
public sealed class DaemonFlow(Func<bool> ask, TimeProvider? clock = null)
{
    /// <summary>"Sample your Flow counters and report them" (an empty payload), written to the daemon's inbox.</summary>
    public const string AskKind = "flow-ask";

    /// <summary>The daemon's answer (<see cref="Report"/>) on the status stream, to every subscriber; not kept.</summary>
    public const string ReportKind = "flow-report";

    /// <summary>The version of both kinds' payloads.</summary>
    public const int Version = 1;

    /// <summary>How many reads may pass with no answer before the daemon's edges are dropped.</summary>
    public const int StaleWindows = 3;

    /// <summary>The <see cref="AskKind"/> payload.</summary>
    public sealed record Ask;

    /// <summary>One edge of a <see cref="Report"/>: its id's parts and its metrics.</summary>
    public sealed record Edge(
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] string To,
        [property: JsonPropertyName("sub")] string? Sub,
        [property: JsonPropertyName("metrics")] FlowEdgeMetrics Metrics);

    /// <summary>The <see cref="ReportKind"/> payload: every edge the daemon counts.</summary>
    public sealed record Report([property: JsonPropertyName("edges")] IReadOnlyList<Edge> Edges);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private IReadOnlyList<GatewayFlow.Row> rows = [];
    private long takenAt;

    private static readonly Lazy<DaemonFlow> process = new(() => new(() => AppBusClient.Publish(AskKind, new Ask(), Version)));

    /// <summary>This machine's daemon, asked on its inbox.</summary>
    public static DaemonFlow Process => process.Value;

    /// <summary>The edges of the last answer; none before the first.</summary>
    public IReadOnlyList<GatewayFlow.Row> Rows
    {
        get { lock (gate) return rows; }
    }

    /// <summary>Raised after an answer was taken or the last one dropped, on the thread that did it.</summary>
    public event Action? Changed;

    /// <summary>Asks the daemon again; its answer comes to <see cref="Take"/>. Drops the last answer when it is older than
    /// <see cref="StaleWindows"/> of <paramref name="window"/>.</summary>
    public void Read(TimeSpan window)
    {
        ask();
        lock (gate)
        {
            if (rows.Count == 0 || clock.GetElapsedTime(takenAt) < window * StaleWindows) return;
            rows = [];
        }
        Changed?.Invoke();
    }

    /// <summary>Takes the daemon's answer.</summary>
    public void Take(Report report)
    {
        lock (gate)
        {
            rows = [.. report.Edges.Where(e => e.Kind.Length > 0 && e.Metrics is not null)
                .Select(e => new GatewayFlow.Row(FlowEdgeId.Of(e.Kind, e.From, e.To, e.Sub), null, e.Metrics))];
            takenAt = clock.GetTimestamp();
        }
        Changed?.Invoke();
    }

    /// <summary>The daemon's side: samples <paramref name="registry"/> and reports each of its edges.</summary>
    public static Report Answer(FlowRegistry registry)
    {
        registry.Sample();
        return new([.. registry.Counters.Select(c => new Edge(c.Id.Kind, c.Id.From, c.Id.To, c.Id.Sub, FlowMetricsModel.Metrics(c)))]);
    }
}
