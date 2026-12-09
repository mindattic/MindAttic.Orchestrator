using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Asks <see cref="FlowMetricsModel.Sample"/> once per <see cref="Flow.FlowOptions.RateWindow"/> (FlowSampleMs) (M.ORCH-T3948,
/// docs/electron/flow.md section 4). The model samples only while a <c>/ui</c> session is subscribed to <c>flow.metrics</c>
/// (<see cref="Watched"/>); with none, a tick reads one flag per session and nothing else.
/// </summary>
internal sealed class FlowMetricsSampler(FlowMetricsModel metrics, Flow.FlowRegistry registry) : BackgroundService
{
    /// <summary>Whether any of <paramref name="sessions"/> is subscribed to <c>flow.metrics</c>.</summary>
    internal static bool Watched(HostSessions sessions) =>
        sessions.All.Any(s => !s.Closed.IsCancellationRequested && s.IsSubscribed(OrchestratorStatePaths.FlowMetrics));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(registry.Options.RateWindow);
        while (await timer.WaitForNextTickAsync(stoppingToken)) metrics.Sample();
    }
}
