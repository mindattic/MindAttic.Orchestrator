using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tabs;

/// <summary>
/// The tabs slice worked out in Core (M.ORCH-T4046), so UiHost publishes it with no WPF: after each pass of
/// <see cref="DashboardModel.LoginsFeed"/>, every CLI this machine hosts (<see cref="TermSessions.Enumerate()"/>) is mirrored into
/// <see cref="DashboardModel.Tabs"/> under its login, in the order it started, with its badge (<see cref="TermActivity.Read"/>) as
/// its status and a locked login's tabs locked, as WPF's tab strip mirrors its panes; the other machines' CLIs opened here (<see cref="TabsModel.Peers"/>) follow them.
/// UiHost runs one over its model. In a mesh each login's tabs are laid out by the shared order (<see cref="TabOrder.Arrange"/> over
/// each tab's <c>tab/{gateway|id}/order</c> row of the shared UI state, M.ORCH-T4100), again whenever such a row changes, and a
/// reorder here writes those rows (<see cref="ShareOrder"/>), so every node lists a login's tabs alike. A tab's own colour is
/// shared the same way (M.ORCH-T4103): its <c>tab/{gateway|id}/color</c> row (<see cref="SharedColors"/>) is laid over the
/// tab's colour, a cleared row giving its login's again, and <see cref="ShareColor"/> writes it.
/// </summary>
public sealed class TabsFeed(DashboardModel model, Func<LoginCardsRead, DateTime, IReadOnlyList<LoginTabs>?> readTabs) : IDisposable
{
    private readonly object mirroring = new();
    private int started;

    /// <summary>The gateway name the mesh knows this machine's sessions by (<see cref="TeamWall.KeyOf"/>), as WPF's tab strip
    /// names them.</summary>
    public Func<string> HereGateway { get; set; } = () => Environment.MachineName;

    /// <summary>Mirrors the tabs after every login cards pass from now on, and lays them out again whenever a tab's shared order
    /// or colour row changes.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
        model.MeshUi.Replica.Changed += OnRowChanged;
    }

    private void OnRowChanged(object? sender, MeshUiReplica.Change change)
    {
        if (!TabOrder.IsSharedKey(change.Key) && !SharedColors.IsTabKey(change.Key)) return;
        try
        {
            lock (mirroring) model.Tabs.Mirror(Arranged(model.Tabs.Slice().Logins));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "A tab's shared order or colour couldn't be laid over the tabs");
        }
    }

    /// <summary>The session key (<c>gateway/id</c>) the mesh knows <paramref name="tab"/> by: its id for another machine's CLI,
    /// which is one already.</summary>
    public string SessionKeyOf(TabEntry tab) => tab.Node is null ? TeamWall.KeyOf(HereGateway(), tab.Id) : tab.Id;

    /// <summary><paramref name="all"/> with each login's tabs laid out by the shared order (<see cref="TabOrder.Arrange"/>): the
    /// tabs with an order row sort among themselves, the rest keep their slots. A tab with a shared colour row is in that
    /// colour, its login's (null) for a cleared row. As given outside a mesh.</summary>
    public IReadOnlyList<LoginTabs> Arranged(IReadOnlyList<LoginTabs> all)
    {
        if (model.MeshFeed.Last is null) return all;
        return [.. all.GroupBy(l => l.Login, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LoginTabs(g.Key, TabOrder.Arrange<TabEntry>([.. g.SelectMany(l => l.Tabs).Select(Coloured)], SessionKeyOf, SharedOrder)))];
    }

    private TabEntry Coloured(TabEntry tab) =>
        SharedColors.From(model.MeshUi.Replica.Get(SharedColors.TabKey(SessionKeyOf(tab)))) is (true, var hex) ? tab with { Color = hex } : tab;

    /// <summary>Tab <paramref name="tabId"/> was moved among its login's tabs here: its new place goes to the shared UI state
    /// (the rows <see cref="TabOrder.Moved"/> picks), so every node lays the tab out there. Nothing outside a mesh.</summary>
    public void ShareOrder(string tabId)
    {
        if (model.MeshFeed.Last is null || model.Tabs.Get(tabId) is not { } tab || model.Tabs.LoginOf(tabId) is not { } login) return;
        foreach (var (key, order) in TabOrder.Moved([.. model.Tabs.TabsFor(login).Select(SessionKeyOf)], SessionKeyOf(tab), SharedOrder))
            model.MeshUi.Replica.Edit(TabOrder.SharedKey(key), TabOrder.ValueOf(order));
        model.MeshUi.Tick();
    }

    /// <summary>Tab <paramref name="tabId"/> was given a colour of its own here, or its login's again: that goes to the shared UI
    /// state under its session key, so every node paints the tab alike. Nothing outside a mesh.</summary>
    public void ShareColor(string tabId)
    {
        if (model.MeshFeed.Last is null || model.Tabs.Get(tabId) is not { } tab) return;
        model.MeshUi.Replica.Edit(SharedColors.TabKey(SessionKeyOf(tab)), SharedColors.ValueOf(tab.Color));
        model.MeshUi.Tick();
    }

    private string? SharedOrder(string sessionKey) => TabOrder.OrderFrom(model.MeshUi.Replica.Value(TabOrder.SharedKey(sessionKey)));

    /// <summary>One pass over <paramref name="cards"/>. Never throws; tabs that couldn't be read keep the last strip.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (readTabs(cards, nowUtc) is not { } tabs) return;
            lock (mirroring) model.Tabs.Mirror(Arranged([.. tabs, .. model.Tabs.Peers.Alive(model.MeshFeed.Last?.Sources)]));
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
        model.MeshUi.Replica.Changed -= OnRowChanged;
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
