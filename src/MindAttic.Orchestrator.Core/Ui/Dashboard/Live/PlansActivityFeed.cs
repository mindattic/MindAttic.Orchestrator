using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Ui.Dashboard.Live;

/// <summary>
/// The plans rows and the activity slice worked out in Core (M.ORCH-T4026), so UiHost publishes them with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/>, the saved plans read from the workspace and the pass's snapshot's repos into
/// <see cref="DashboardModel.Plans"/>, and the snapshot's agent board into <see cref="DashboardModel.LiveActivity"/>, as WPF's root
/// tab does with its refresh. UiHost runs one over its model.
/// </summary>
public sealed class PlansActivityFeed(DashboardModel model, Func<LoginCardsRead, DateTime, IReadOnlyList<PlanEntry>?> readPlans) : IDisposable
{
    private int started;

    /// <summary>Works both out after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
    }

    /// <summary>One pass over <paramref name="cards"/>. Never throws; plans that couldn't be read keep the last list.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (readPlans(cards, nowUtc) is { } plans) model.Plans.Apply(plans, nowUtc);
            model.LiveActivity.Sync(cards.Snapshot.Agents, nowUtc);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The plans and live activity couldn't be worked out");
        }
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
    }

    /// <summary>The plans saved in <paramref name="model"/>'s workspace and the snapshot's repos, as WPF's refresh reads them.</summary>
    public static Func<LoginCardsRead, DateTime, IReadOnlyList<PlanEntry>?> Reader(DashboardModel model) =>
        (cards, _) => Plans.PlansModel.Read(model.Aggregator.Options.WorkspaceRoot, cards.Snapshot, cards.Settings);
}
