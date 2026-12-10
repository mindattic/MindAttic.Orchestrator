using System.Globalization;
using System.Text;
using MindAttic.Orchestrator.Health;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;
using MemoryLevel = MindAttic.Orchestrator.Activity.MemoryLevel;

namespace MindAttic.Orchestrator.Flow;

/// <summary>The Flow health lines, as the settings set them (M.ORCH-T3964).</summary>
public sealed record FlowHealthLimits(
    int StallDegradedSeconds,
    int StallUnhealthySeconds,
    int ChatSilentDegradedMinutes,
    int ChatSilentUnhealthyMinutes,
    int LoginMarginPercent,
    int HostRestartSeconds)
{
    public static FlowHealthLimits Of(OrchestratorSettings s) => new(
        s.FlowStallDegradedSeconds, s.FlowStallUnhealthySeconds,
        s.FlowChatSilentDegradedMinutes, s.FlowChatSilentUnhealthyMinutes,
        s.FlowLoginMarginPercent, s.FlowHostRestartSeconds);
}

/// <summary>A host the shell or the Daemon expects to be running, by its Flow node id; <paramref name="StartedUtc"/> is null
/// when it can't be found (its discovery file's pid is gone or hello failed).</summary>
public sealed record FlowExpectedHost(string NodeId, DateTimeOffset? StartedUtc);

/// <summary>A login's used percent of its 5-hour and weekly windows against the member's cutoffs (all percents).</summary>
public sealed record FlowLoginUse(string Login, double FiveHourUsed, double FiveHourCutoff, double WeeklyUsed, double WeeklyCutoff);

/// <summary>Everything Flow health is graded from. <paramref name="Memory"/> is the memory guard's level by machine node id
/// (<c>m:&lt;nodeId&gt;</c>); <paramref name="TurnsRunning"/> is <c>ChatHostFlow.Latest.TurnsRunning</c>, null before ChatHost
/// reported; <paramref name="Stale"/> is the machine node ids of the peers whose summaries went stale (<c>FlowPeers.Stale</c>).</summary>
public sealed record FlowHealthInputs(
    FlowTopologySlice? Topology,
    FlowMetricsSlice? Metrics,
    IReadOnlyList<FlowExpectedHost> ExpectedHosts,
    IReadOnlyDictionary<string, MemoryLevel> Memory,
    IReadOnlyList<FlowLoginUse> Logins,
    long? TurnsRunning,
    DateTimeOffset Now,
    IReadOnlyList<string>? Stale = null);

/// <summary>One node's, edge's or login's grade and why; the reason is empty while healthy.</summary>
public sealed record FlowGrade(HealthGrade Grade, string Reason)
{
    public static readonly FlowGrade Healthy = new(HealthGrade.Healthy, "");

    /// <summary>The grade's wire word, as the renderer's <c>healthTone</c> reads it.</summary>
    public string Wire => FlowHealth.ToWire(Grade);
}

/// <summary>The graded Flow: by node id, by edge id and by login.</summary>
public sealed record FlowHealthReport(
    IReadOnlyDictionary<string, FlowGrade> Nodes,
    IReadOnlyDictionary<string, FlowGrade> Edges,
    IReadOnlyDictionary<string, FlowGrade> Logins)
{
    /// <summary>The worst grade anywhere; healthy when there is nothing to grade.</summary>
    public HealthGrade Status =>
        Nodes.Values.Concat(Edges.Values).Concat(Logins.Values).Select(g => g.Grade).DefaultIfEmpty(HealthGrade.Healthy).Max();
}

/// <summary>
/// Flow's health rules (M.ORCH-T4700, docs/electron/flow.md section 3), pure: inputs in, grades out, no I/O and no clock (the
/// caller passes now). An edge stalls with data queued and no activity for <c>FlowStall*Seconds</c>; a mesh link off Tailscale
/// with no round trip is down and one on a relay is degraded; an expected host missing is unhealthy and one up for less than
/// <c>FlowHostRestartSeconds</c> is restarting, degraded; the memory guard's Tight is degraded and Critical or Emergency
/// unhealthy; a peer machine whose summary went stale is degraded, stale (M.ORCH-T4705); a login at a cutoff is unhealthy and within <c>FlowLoginMarginPercent</c> of one degraded; the claude edge with
/// turns running and no chat event for <c>FlowChatSilent*Minutes</c> is silent. A node's grade is the worst of its own checks;
/// an edge's grade never colours its nodes; an idle edge is healthy.
/// </summary>
public static class FlowHealth
{
    /// <summary>The wire word of a grade: <c>healthy</c>, <c>degraded</c> or <c>unhealthy</c>.</summary>
    public static string ToWire(HealthGrade grade) => grade switch
    {
        HealthGrade.Healthy => "healthy",
        HealthGrade.Degraded => "degraded",
        _ => "unhealthy",
    };

    public static FlowHealthReport Grade(FlowHealthInputs inputs, FlowHealthLimits limits)
    {
        var nodes = new Dictionary<string, List<(HealthGrade Grade, string Reason)>>(StringComparer.Ordinal);
        var edges = new Dictionary<string, List<(HealthGrade Grade, string Reason)>>(StringComparer.Ordinal);
        var logins = new Dictionary<string, List<(HealthGrade Grade, string Reason)>>(StringComparer.Ordinal);

        static List<(HealthGrade, string)> Checks(Dictionary<string, List<(HealthGrade, string)>> map, string id) =>
            map.TryGetValue(id, out var list) ? list : map[id] = [];

        foreach (var node in inputs.Topology?.Nodes ?? []) Checks(nodes, node.Id);

        foreach (var host in inputs.ExpectedHosts)
        {
            var checks = Checks(nodes, host.NodeId);
            if (host.StartedUtc is not { } started)
            {
                checks.Add((HealthGrade.Unhealthy, "not running"));
                continue;
            }
            var up = inputs.Now - started;
            if (up.TotalSeconds < limits.HostRestartSeconds)
                checks.Add((HealthGrade.Degraded, $"restarted {Seconds(up)} ago"));
        }

        foreach (var (machine, level) in inputs.Memory)
        {
            var grade = level switch
            {
                MemoryLevel.Ok => HealthGrade.Healthy,
                MemoryLevel.Tight => HealthGrade.Degraded,
                _ => HealthGrade.Unhealthy,
            };
            var checks = Checks(nodes, machine);
            if (grade != HealthGrade.Healthy) checks.Add((grade, $"memory {level.ToString().ToLowerInvariant()}"));
        }

        foreach (var machine in inputs.Stale ?? []) Checks(nodes, machine).Add((HealthGrade.Degraded, "stale"));

        var stall = new HealthLine(limits.StallDegradedSeconds, limits.StallUnhealthySeconds, LowerIsWorse: false);
        var silent = new HealthLine(limits.ChatSilentDegradedMinutes * 60.0, limits.ChatSilentUnhealthyMinutes * 60.0, LowerIsWorse: false);
        foreach (var edge in inputs.Topology?.Edges ?? [])
        {
            var checks = Checks(edges, edge.Id);
            FlowEdgeMetrics? row = null;
            inputs.Metrics?.Edges.TryGetValue(edge.Id, out row);
            var last = LastActivity(row);

            if (row?.Queue is long queued && queued > 0)
            {
                var idle = last is { } at ? (inputs.Now - at).TotalSeconds : double.PositiveInfinity;
                var grade = stall.Grade(idle);
                if (grade != HealthGrade.Healthy)
                    checks.Add((grade, last is null ? $"{queued} queued, never sent" : $"{queued} queued, nothing sent for {Seconds(inputs.Now - last.Value)}"));
            }

            if (edge.Kind == "mesh" && edge.Path != "tailscale")
            {
                if (row is not null && row.RoundTripMs is null) checks.Add((HealthGrade.Unhealthy, "link down"));
                else if (edge.Path is "relay" or "relay-ws") checks.Add((HealthGrade.Degraded, $"relayed ({edge.Path})"));
            }

            if (edge.Kind == ChatHostFlow.ClaudeKind && inputs.TurnsRunning is long turns && turns > 0 && last is { } lastEvent)
            {
                var quiet = inputs.Now - lastEvent;
                var grade = silent.Grade(quiet.TotalSeconds);
                if (grade != HealthGrade.Healthy)
                    checks.Add((grade, $"{turns} turn{(turns == 1 ? "" : "s")} running, no chat event for {Minutes(quiet)}"));
            }
        }

        foreach (var login in inputs.Logins)
        {
            var checks = Checks(logins, login.Login);
            Cutoff(checks, "5-hour", login.FiveHourUsed, login.FiveHourCutoff, limits.LoginMarginPercent);
            Cutoff(checks, "weekly", login.WeeklyUsed, login.WeeklyCutoff, limits.LoginMarginPercent);
        }

        return new FlowHealthReport(Fold(nodes), Fold(edges), Fold(logins));
    }

    /// <summary>The report as text for <c>orchestrator flow</c>: the overall grade, then every node, edge and login that isn't
    /// healthy, worst first, one per line.</summary>
    public static string Render(FlowHealthReport report)
    {
        var rows = report.Nodes.Select(p => (What: "node", Id: p.Key, p.Value))
            .Concat(report.Edges.Select(p => (What: "edge", Id: p.Key, p.Value)))
            .Concat(report.Logins.Select(p => (What: "login", Id: p.Key, p.Value)))
            .Where(r => r.Value.Grade != HealthGrade.Healthy)
            .OrderByDescending(r => r.Value.Grade).ThenBy(r => r.What, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"Flow: {ToWire(report.Status)} ({report.Nodes.Count} nodes, {report.Edges.Count} edges, {report.Logins.Count} logins)\n");
        foreach (var r in rows)
            text.Append(CultureInfo.InvariantCulture, $"  {ToWire(r.Value.Grade),-9} {r.What,-5} {r.Id}: {r.Value.Reason}\n");
        return text.ToString();
    }

    private static void Cutoff(List<(HealthGrade, string)> checks, string window, double used, double cutoff, int margin)
    {
        if (used >= cutoff)
            checks.Add((HealthGrade.Unhealthy, $"{window} {Percent(used)} at its {Percent(cutoff)} cutoff"));
        else if (used >= cutoff - margin)
            checks.Add((HealthGrade.Degraded, $"{window} {Percent(used)} near its {Percent(cutoff)} cutoff"));
    }

    private static Dictionary<string, FlowGrade> Fold(Dictionary<string, List<(HealthGrade Grade, string Reason)>> map) =>
        map.ToDictionary(p => p.Key, p =>
        {
            var bad = p.Value.Where(c => c.Grade != HealthGrade.Healthy).ToList();
            return bad.Count == 0
                ? FlowGrade.Healthy
                : new FlowGrade(bad.Max(c => c.Grade), string.Join("; ", bad.OrderByDescending(c => c.Grade).Select(c => c.Reason)));
        }, StringComparer.Ordinal);

    private static DateTimeOffset? LastActivity(FlowEdgeMetrics? row) =>
        row?.LastActivity is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : null;

    private static string Seconds(TimeSpan span) => $"{Math.Max(0, (long)span.TotalSeconds).ToString(CultureInfo.InvariantCulture)}s";

    private static string Minutes(TimeSpan span) => $"{Math.Max(0, (long)span.TotalMinutes).ToString(CultureInfo.InvariantCulture)}m";

    private static string Percent(double value) => $"{value.ToString("0.#", CultureInfo.InvariantCulture)}%";
}
