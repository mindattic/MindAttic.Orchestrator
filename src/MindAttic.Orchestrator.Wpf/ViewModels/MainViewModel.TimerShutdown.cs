namespace MindAttic.Orchestrator.Wpf.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>The dashboard is exiting (M.ORCH-T3197): lets go of the root's long-lived timers, which otherwise run until the
    /// process dies - the mesh read's pool timer (never disposed; a disposed timer's own re-arm in <c>OnMeshTimer</c> is a
    /// harmless no-op, and <c>MeshTick</c>'s <c>??=</c> doesn't make a new one), the one-shot tab-clock timer and its handler,
    /// the idle parker's timer (an idle time of zero stops it and keeps it off) and the presence timer. Never throws.</summary>
    internal void StopTimers()
    {
        try
        {
            presenceTimer?.Stop();
            if (clockTimer is { } clock) { clock.Stop(); clock.Tick -= OnClockTick; }
            idleParker?.SetIdleFor(TimeSpan.Zero);
            meshTimer?.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "Stopping the dashboard's timers failed; contained");
        }
    }
}
