using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.SideBar.Ui.Dashboard.Sessions;
using MindAttic.SideBar.Ui.Dashboard.Sidebar;

namespace MindAttic.SideBar.UiHost;

/// <summary>Starts UiHost's one <see cref="DashboardModel"/> with the host and stops it (giving up the dispatch lease) at exit
/// (M.ORCH-T3645); <see cref="SliceAdapter"/> publishes its slices (M.ORCH-T3771). While it runs, the ticket tree follows the
/// ticket database (M.ORCH-T3872) and the login cards are worked out in Core (M.ORCH-T4020), the sidebar built from them
/// (M.ORCH-T4021), with the other mesh machines from Core's mesh read (M.ORCH-T4030), and the work, users, orgs, plans and activity slices from the same
/// reads (M.ORCH-T4024, M.ORCH-T4025, M.ORCH-T4026), as are the tabs, hostStats and billing slices (M.ORCH-T4046), the waiting and notices slices (M.ORCH-T4055) and the notifications and inbox slices (M.ORCH-T4056), the host's consent requests on a member's PC among them (M.ORCH-T4063), and the presence slice's other nodes' marks (M.ORCH-T4074); the status stream's pushed meter readings are laid over the login cards
/// (M.ORCH-T4051). With <see cref="UiHostOptions.RestoreSessions"/> the last run's tabs whose CliHost died come back at start and the
/// open CLIs are kept for the next start (<see cref="StartRestore"/>, M.ORCH-T4085).</summary>
internal sealed class DashboardModelService(DashboardModel model, IElectronEvents events, UiHostOptions options) : IHostedService
{
    private readonly CancellationTokenSource stopping = new();
    private Task? watching;
    private Task? following;
    private readonly SidebarFeed sidebar = new(model);
    private readonly StartRestore restore = new(model);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        model.Start();
        CommitRuns.For(model).Published += events.Publish;
        WelcomeCommands.For(model).Published += events.Publish;
        sidebar.Start();
        model.MeshFeed.Start();
        model.WorkFeed.Start();
        model.PeopleFeed.Start();
        model.PlansActivityFeed.Start();
        model.TabsFeed.Start();
        // M.ORCH-T4926: Show CLI windows, applied to each CLI that starts from now on; only UiHost watches, so one window opens.
        CliVisibility.Watch(model);
        model.HostStatusFeed.Start();
        model.NoticesFeed.Start();
        model.InboxFeed.Start();
        model.LoginsFeed.Start();
        model.PresenceFeed.Start();
        watching = model.TicketTree.WatchAsync(stopping.Token);
        _ = ProjectsModel.For(model).RefreshAsync(stopping.Token);
        _ = Task.Run(AuditRunModel.For(model).Load);
        following = model.FollowStatusAsync(stopping.Token);
        if (options.RestoreSessions)
            _ = Task.Run(async () =>
            {
                restore.Begin();
                restore.Track();
                await restore.RestoreAllAsync().ConfigureAwait(false);
            });
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        restore.Exit();
        restore.Dispose();
        if (watching is not null) await watching.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (following is not null)
            try { await following.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        model.LoginsFeed.Dispose();
        model.MeshFeed.Dispose();
        model.WorkFeed.Dispose();
        model.PeopleFeed.Dispose();
        model.PlansActivityFeed.Dispose();
        model.TabsFeed.Dispose();
        model.HostStatusFeed.Dispose();
        model.NoticesFeed.Dispose();
        model.InboxFeed.Dispose();
        model.PresenceFeed.Dispose();
        model.Presence.End();
        model.Consents.Dispose();
        sidebar.Dispose();
        model.Stop();
    }
}
