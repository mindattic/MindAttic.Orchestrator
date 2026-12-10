using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Asks <see cref="FlowMetricsModel.Sample"/> once per <see cref="Flow.FlowOptions.RateWindow"/> (FlowSampleMs) (M.ORCH-T3948,
/// docs/electron/flow.md section 4). The model samples only while a <c>/ui</c> session is subscribed to <c>flow.metrics</c>
/// (<see cref="Watched"/>) or a peer has lately said it watches them (<see cref="FlowPeerWatch"/>, M.ORCH-T4706); with neither, a
/// tick reads one flag per session and nothing else. While a session of its own watches, it marks the <see cref="FlowBook"/> every
/// <see cref="FlowPeerWatch.Recheck"/>, so the Gateway's pulls tell this node's peers to sample theirs.
/// </summary>
internal sealed class FlowMetricsSampler(FlowMetricsModel metrics, Flow.FlowRegistry registry, HostSessions sessions, FlowBook book) : BackgroundService
{
    private DateTime markedUtc = DateTime.MinValue;

    /// <summary>Whether any of <paramref name="sessions"/> is subscribed to <c>flow.metrics</c>.</summary>
    internal static bool Watched(HostSessions sessions) =>
        sessions.All.Any(s => !s.Closed.IsCancellationRequested && s.IsSubscribed(OrchestratorStatePaths.FlowMetrics));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(registry.Options.RateWindow);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Mark();
            metrics.Sample();
        }
    }

    private void Mark()
    {
        var now = DateTime.UtcNow;
        if (now - markedUtc < FlowPeerWatch.Recheck || !Watched(sessions)) return;
        markedUtc = now;
        try { book.MarkWatching(now); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Whether a peer said it watches this node's Flow metrics within <see cref="FlowBook.MarkWindow"/> (M.ORCH-T4706), as the
/// Gateway marked it in <paramref name="book"/>; read from the book at most once per <see cref="Recheck"/>.
/// </summary>
internal sealed class FlowPeerWatch(FlowBook book)
{
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(5);

    private readonly Lock gate = new();
    private DateTime checkedUtc = DateTime.MinValue;
    private bool asked;

    public bool Asked
    {
        get
        {
            lock (gate)
            {
                var now = DateTime.UtcNow;
                if (now - checkedUtc < Recheck) return asked;
                checkedUtc = now;
                return asked = book.Asked(now);
            }
        }
    }
}
