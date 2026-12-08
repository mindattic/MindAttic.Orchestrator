using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Tickets;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>What one pass of the work slices reads beside the login cards' read (M.ORCH-T4024): the plan of its snapshot, the
/// re-delegation notes, the agents not retired (null when the table can't be read), the recently closed tickets and every
/// ticket's friendly name.</summary>
public sealed record WorkRead(SchedulePlan Plan, IReadOnlyDictionary<string, string> Delegations, IReadOnlyList<Agent>? Agents,
    IReadOnlyList<ClosedTicket> Closed, IReadOnlyDictionary<string, string> Names);

/// <summary>
/// The assigned, agents and repos slices worked out in Core (M.ORCH-T4024), so UiHost publishes them with no WPF: after each pass
/// of <see cref="DashboardModel.LoginsFeed"/>, from the same snapshot and logins, by the rules WPF's global tab applies its plan,
/// its agents read and its people by. UiHost runs one over its model.
/// </summary>
public sealed class WorkFeed(DashboardModel model, Func<LoginCardsRead, DateTime, WorkRead?> read) : IDisposable
{
    private int started;

    /// <summary>Works the slices out after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
    }

    /// <summary>One pass over <paramref name="cards"/>: reads the rest and sets the three slices. Never throws.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (read(cards, nowUtc) is { } work)
                Apply(model.Work, cards, work, id => model.Tabs.Moves.ForTicket(id)?.Text, nowUtc);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The work slices couldn't be worked out");
        }
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
    }

    /// <summary>A reader of <paramref name="model"/>'s stores, keeping its own closed-ticket and name sources across passes.</summary>
    public static Func<LoginCardsRead, DateTime, WorkRead?> Reader(DashboardModel model)
    {
        var closed = new ClosedTicketSource();
        var names = new TicketNameSource();
        var root = model.Aggregator.Options.WorkspaceRoot;
        return (cards, nowUtc) =>
        {
            var plan = Scheduler.Plan(cards.Snapshot, cards.Settings, model.Store.LoadAssignments());
            IReadOnlyList<ClosedTicket> recent = [];
            try { recent = closed.Read(root, nowUtc); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { OrchestratorLog.For("Dashboard").Warning(ex, "Closed tickets read failed"); }
            IReadOnlyDictionary<string, string> named = new Dictionary<string, string>();
            try { named = names.Names(root); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            return new(plan, Redelegation.Load(model.Store), AgentRows.Read(model.Aggregator.Db), recent, named);
        };
    }

    /// <summary>Sets <paramref name="work"/>'s slices from <paramref name="cards"/>' logins and snapshot and <paramref name="read"/>:
    /// each login with an email, the global login's flagged, its person's room from the roster's readings and the settings' cutoffs
    /// (the API key's from its credit); <paramref name="movingText"/> names the move holding a ticket (null for none). The agents
    /// slice stays as it was when the agents couldn't be read.</summary>
    public static void Apply(WorkModel work, LoginCardsRead cards, WorkRead read, Func<string, string?> movingText, DateTime nowUtc)
    {
        var snapshot = cards.Snapshot;
        var people = new List<PersonEntry> { PersonEntry.Of(null, "Unassigned", "", null, true) };
        var logins = new List<(string Login, bool IsGlobal)>();
        foreach (var tab in cards.Tabs)
        {
            if ((tab.Email ?? snapshot.GlobalEmail) is not { } email) continue;
            logins.Add((email, tab.IsGlobal));
            if (tab.IsApiKey)
            {
                var spend = snapshot.ApiSpend;
                people.Add(PersonEntry.Of(email, tab.Title,
                    spend?.LeftUsd is { } left ? $"{ApiSpend.Usd(left)} left" : spend is null ? "" : $"{ApiSpend.Usd(spend.TodayUsd)} today",
                    spend is { OutOfCredit: true } ? "its API credit is spent" : null, tab.SignedIn));
                continue;
            }
            var row = cards.Rows.FirstOrDefault(r => TicketPins.Same(r.Email, email));
            var week = row?.WeekUsedAt(nowUtc);
            people.Add(PersonEntry.Of(email, tab.Title, AssignedWork.WeekLeft(week),
                TicketPins.OutOfRoom(tab.SignedIn, row?.FiveHourUsedAt(nowUtc), week, cards.Settings.PaceTargetPercent, cards.Settings.WeeklyStopPercent),
                tab.SignedIn));
        }
        work.SetAssigned(people, logins, read.Plan.Queue, read.Closed, id => read.Names.GetValueOrDefault(id), nowUtc);
        if (read.Agents is { } agents) work.SetAgents(agents, logins.Select(l => l.Login), nowUtc);
        work.SetRepos(snapshot.Repos, read.Plan, read.Delegations, q => movingText(q.Id) ?? q.Moving?.Text, nowUtc);
    }
}
