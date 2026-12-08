using MindAttic.Orchestrator.Ui.Dashboard;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>Starts UiHost's one <see cref="DashboardModel"/> with the host and stops it (giving up the dispatch lease) at exit
/// (M.ORCH-T3645); <see cref="SliceAdapter"/> publishes its slices (M.ORCH-T3771). While it runs, the ticket tree follows the
/// ticket database (M.ORCH-T3872).</summary>
internal sealed class DashboardModelService(DashboardModel model) : IHostedService
{
    private readonly CancellationTokenSource stopping = new();
    private Task? watching;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        model.Start();
        watching = model.TicketTree.WatchAsync(stopping.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        if (watching is not null) await watching.WaitAsync(cancellationToken).ConfigureAwait(false);
        model.Stop();
    }
}
