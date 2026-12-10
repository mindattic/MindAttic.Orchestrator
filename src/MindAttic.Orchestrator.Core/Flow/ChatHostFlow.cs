using System.Globalization;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Flow;

/// <summary>
/// A node's Flow counters for its ChatHost (M.ORCH-T4697, docs/electron/flow.md section 1), fed from the <c>flow.report</c> ChatHost
/// sends UiHost: the latest report's gauges (open chats, running turns, held messages, waiting asks) and one <c>claude</c> edge from
/// ChatHost to its chats' claude processes, received being the chat events ChatHost took and sent the messages it sent to Claude.
/// Until ChatHost reports there is no edge: unknown, not zero.
/// </summary>
public sealed class ChatHostFlow(FlowRegistry registry, string selfNodeId)
{
    public const string ClaudeKind = "claude";

    private FlowCounter? counter;

    public FlowRegistry Registry => registry;

    public FlowEdgeId Edge => FlowEdgeId.Of(ClaudeKind, $"p:{selfNodeId}:chathost", $"p:{selfNodeId}:claude");

    /// <summary>The latest report; null before the first.</summary>
    public FlowReportParams? Latest { get; private set; }

    /// <summary>Takes one report: its gauges as <see cref="Latest"/>, its totals into the edge's counter.</summary>
    public void Take(FlowReportParams report)
    {
        Latest = report;
        var at = DateTimeOffset.TryParse(report.AtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : DateTimeOffset.UtcNow;
        (counter ??= registry.Counter(Edge)).Report(0, 0, report.MessagesTotal, report.EventsTotal, 0, at);
    }
}
