using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tabs;

/// <summary>
/// The tabs slice worked out in Core (M.ORCH-T4046), so UiHost publishes it with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/>, every CLI this machine hosts (<see cref="TermSessions.Enumerate()"/>) is mirrored into
/// <see cref="DashboardModel.Tabs"/> under its login, in the order it started, with its badge (<see cref="TermActivity.Read"/>) as
/// its status and a locked login's tabs locked, as WPF's tab strip mirrors its panes; the other machines' CLIs opened here (<see cref="TabsModel.Peers"/>) follow them.
/// UiHost runs one over its model.
/// </summary>
public sealed class TabsFeed(DashboardModel model, Func<LoginCardsRead, DateTime, IReadOnlyList<LoginTabs>?> readTabs) : IDisposable
{
    private int started;

    /// <summary>Mirrors the tabs after every login cards pass from now on.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
    }

    /// <summary>One pass over <paramref name="cards"/>. Never throws; tabs that couldn't be read keep the last strip.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (readTabs(cards, nowUtc) is { } tabs) model.Tabs.Mirror([.. tabs, .. model.Tabs.Peers.Alive(model.MeshFeed.Last?.Sources)]);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The tabs couldn't be worked out");
        }
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
    }

    /// <summary>This machine's hosted CLIs and their badges as of the pass.</summary>
    public static Func<LoginCardsRead, DateTime, IReadOnlyList<LoginTabs>?> Reader() =>
        (cards, nowUtc) => Build(TermSessions.Enumerate(), TermActivity.Read(nowUtc), cards);

    /// <summary>Every running session in <paramref name="sessions"/> as a tab under its login (the global login's when it names
    /// none), by login, each login's in the order they started; its status from its badge in <paramref name="badges"/>.</summary>
    public static IReadOnlyList<LoginTabs> Build(IEnumerable<TermSessionRecord> sessions, IReadOnlyDictionary<string, TermActivityEntry> badges,
        LoginCardsRead cards)
    {
        var global = cards.Snapshot.GlobalEmail ?? "";
        return [.. sessions.Where(s => !s.Exited && s.Id.Length > 0)
            .OrderBy(s => s.StartedUtc)
            .GroupBy(s => s.Login ?? global, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LoginTabs(g.Key, [.. g.Select(s => EntryOf(s, badges.GetValueOrDefault(s.Id), Locked(cards, g.Key)))]))];
    }

    /// <summary><paramref name="session"/> as the tabs slice holds it: named for its repo, else its title, else its id.</summary>
    public static TabEntry EntryOf(TermSessionRecord session, TermActivityEntry? badge, bool locked) =>
        new(session.Id, TabKind.Terminal, NameOf(session), TabStatusRules.StateOf(
                badge?.Activity is TermActivity.Busy or TermActivity.Paced ? TabActivity.Busy : TabActivity.Idle,
                locked, asking: badge?.Activity == TermActivity.Asking),
            null, "", Repo: session.Repo);

    private static string NameOf(TermSessionRecord session) =>
        !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo
        : !string.IsNullOrWhiteSpace(session.Title) ? session.Title
        : session.Id;

    private static bool Locked(LoginCardsRead cards, string login) =>
        AccountDirs.Normalize(login) is { } email && LoginLocks.For(cards.Locks, email) is not null;
}
