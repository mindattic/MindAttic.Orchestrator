using MindAttic.Orchestrator.Ui.Dashboard;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>Starts UiHost's one <see cref="DashboardModel"/> with the host and stops it (giving up the dispatch lease) at exit
/// (M.ORCH-T3645); <see cref="SliceAdapter"/> publishes its slices (M.ORCH-T3771).</summary>
internal sealed class DashboardModelService(DashboardModel model) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        model.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        model.Stop();
        return Task.CompletedTask;
    }
}
