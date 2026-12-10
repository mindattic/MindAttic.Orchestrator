using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.UiHost.Chats;

/// <summary>
/// Runs <see cref="ChatAllocate"/> after each pass of the dashboard model's login cards (M.ORCH-T4685). It runs here rather than in
/// the daemon because UiHost holds the ChatHost link (<see cref="ChatHostLink.SendAsync"/>) and the chats slice, while the daemon has
/// no way to call UiHost; the pass already reads the snapshot and settings the plan is worked out from, as the work slices are.
/// </summary>
internal sealed class ChatAllocator(DashboardModel model, ChatAllocate allocate, ILogger<ChatAllocator> logger) : IHostedService
{
    private readonly CancellationTokenSource stopping = new();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        model.LoginsFeed.Passed += Pass;
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        model.LoginsFeed.Passed -= Pass;
        await stopping.CancelAsync().ConfigureAwait(false);
    }

    private void Pass(LoginCardsRead cards, DateTime nowUtc) => _ = Task.Run(async () =>
    {
        try
        {
            var plan = Scheduler.Plan(cards.Snapshot, cards.Settings, model.Store.LoadAssignments());
            foreach (var line in await allocate.TickAsync(plan, cards.Snapshot, cards.Settings, nowUtc, stopping.Token).ConfigureAwait(false))
                logger.LogInformation("{Line}", line);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Allocating to chats failed; contained");
        }
    });
}
