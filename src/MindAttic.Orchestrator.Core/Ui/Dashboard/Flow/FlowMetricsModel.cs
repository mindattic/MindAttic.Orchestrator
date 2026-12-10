using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard.Flow;

/// <summary>
/// The flow.metrics slice (M.ORCH-T3948, docs/electron/flow.md sections 4 and 5): each edge of a process's
/// <see cref="FlowRegistry"/> with its rates, last activity, errors and round trip. A host calls <see cref="Sample"/> once per
/// <see cref="FlowOptions.RateWindow"/>; it samples nothing while <paramref name="watched"/> says no client is subscribed, and
/// the totals go on counting, so the first rate after a subscribe is right. Each sample also asks this machine's Gateway for
/// the edges it counts (<see cref="GatewayFlow"/>, M.ORCH-T4430: <paramref name="gateway"/>, <see cref="GatewayFlow.Process"/>
/// when null), which has one <see cref="FlowOptions.RateWindow"/> to answer, and asks the daemon for the edges it counts
/// (<see cref="DaemonFlow"/>, M.ORCH-T4487: <paramref name="daemon"/>, <see cref="DaemonFlow.Process"/> when null), whose last
/// answer is added; an edge both count keeps the registry's row, then the Gateway's. No
/// edge's owner reports a queue yet, so every queue is null: unknown, not zero.
/// </summary>
public sealed class FlowMetricsModel(FlowRegistry registry, Func<bool> watched, TimeProvider? clock = null, GatewayFlow? gateway = null,
    DaemonFlow? daemon = null) : IUiSliceSource
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly GatewayFlow gateway = gateway ?? GatewayFlow.Process;
    private readonly DaemonFlow daemon = daemon ?? DaemonFlow.Process;
    private volatile FlowMetricsSlice current = new(null, new Dictionary<string, FlowEdgeMetrics>());

    /// <summary>The last sample; no edges before the first.</summary>
    public FlowMetricsSlice Current => current;

    /// <summary>Raised after each sample taken, on the sampler's thread.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => OrchestratorStatePaths.FlowMetrics;

    object IUiSliceSource.Slice() => current;

    /// <summary>Samples every counter and publishes the result while someone watches; false, and nothing read, when nobody does.</summary>
    public bool Sample()
    {
        if (!watched()) return false;

        registry.Sample();
        daemon.Read(registry.Options.RateWindow);
        gateway.Read(registry.Options.RateWindow);
        var edges = registry.Counters.ToDictionary(c => c.Id.Value, Metrics, StringComparer.Ordinal);
        foreach (var row in gateway.Rows.Concat(daemon.Rows)) edges.TryAdd(row.Id.Value, row.Metrics);
        current = new(clock.GetUtcNow().UtcDateTime.ToString("O"), edges);
        Changed?.Invoke();
        return true;
    }

    /// <summary>One counter's row as the slice shows it.</summary>
    public static FlowEdgeMetrics Metrics(FlowCounter counter)
    {
        var totals = counter.Totals;
        var rate = counter.Rate;
        return new(rate.BytesSent, rate.BytesReceived, rate.MessagesSent, rate.MessagesReceived, null,
            totals.LastActivity?.UtcDateTime.ToString("O"), totals.Errors, counter.RoundTrip?.TotalMilliseconds);
    }
}
