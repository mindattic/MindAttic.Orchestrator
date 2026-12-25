using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard.Logins;

namespace MindAttic.SideBar.Ui.Dashboard.Tabs;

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
/// <para>In a mesh or not, a tab here keeps its own place and colour in its session's <see cref="TermPaneFile"/>, where WPF's
/// strip keeps them (M.ORCH-T4227): a reorder stamps <see cref="PaneRequest.Order"/> on each of the login's tabs and a recolour
/// sets <see cref="PaneRequest.CustomColor"/>, and every pass lays the tabs out and paints them from those files
/// (<see cref="Kept"/>) before the shared rows, so neither is undone by the next pass or a restart of the host.</para>
/// </summary>
public sealed class TabsFeed(DashboardModel model, Func<LoginCardsRead, DateTime, IReadOnlyList<LoginTabs>?> readTabs) : IDisposable
{
    private readonly object mirroring = new();
    private int started;

    /// <summary>The gateway name the mesh knows this machine's sessions by (<see cref="TeamWall.KeyOf"/>), as WPF's tab strip
    /// names them.</summary>
    public Func<string> HereGateway { get; set; } = () => Environment.MachineName;

    /// <summary>The pane file of the session a tab here shows (<see cref="TermPaneFile.Read"/>); null for none.</summary>
    public Func<string, PaneRequest?> ReadPane { get; set; } = id => TermPaneFile.Read(id);

    /// <summary>Saves a change to the pane file of the session a tab here shows (<see cref="SavePaneFile"/>); false when it
    /// has no session or the file couldn't be written.</summary>
    public Func<string, Func<PaneRequest, PaneRequest>, bool> SavePane { get; set; } = (id, change) => SavePaneFile(id, change);

    /// <summary>Session <paramref name="id"/>'s pane file with <paramref name="change"/> made to it, built from the session's
    /// record when it has none (<see cref="TermPaneFile.FromRecord"/>); false for no such session or a file that couldn't be
    /// written.</summary>
    public static bool SavePaneFile(string id, Func<PaneRequest, PaneRequest> change, string? directory = null)
    {
        var request = TermPaneFile.Read(id, directory) ?? (TermSessions.Get(id, directory) is { } session ? TermPaneFile.FromRecord(session) : null);
        return request is not null && TermPaneFile.Write(id, change(request), directory);
    }

    /// <summary><paramref name="login"/>'s tabs of this machine as their pane files have them (M.ORCH-T4227): by the place each
    /// was last moved to (<see cref="PaneRequest.Order"/>, as WPF's strip sorts them), one with none after those in the order
    /// given, each in the colour picked for it (<see cref="PaneRequest.CustomColor"/>) and by the name the owner gave it
    /// (<see cref="PaneRequest.CustomName"/>, M.ORCH-T5381), else the one it was built with (its repo's).</summary>
    public LoginTabs Kept(LoginTabs login)
    {
        var panes = login.Tabs.Select(t => (Tab: t, Pane: t.Node is null ? ReadPane(t.Id) : null)).ToList();
        if (panes.All(p => p.Pane is null)) return login;
        return login with
        {
            Tabs = [.. panes.OrderBy(p => p.Pane?.Order ?? long.MaxValue).Select(p => Named(Painted(p.Tab, p.Pane), p.Pane))],
        };
    }

    private static TabEntry Painted(TabEntry tab, PaneRequest? pane) =>
        LoginLook.CleanColor(pane?.CustomColor) is { } hex ? tab with { Color = hex } : tab;

    private static TabEntry Named(TabEntry tab, PaneRequest? pane) =>
        pane is { CustomName: { Length: > 0 } name, AutoNamed: false } && !AdoptedClis.IsAdopted(tab.Id) ? tab with { Title = name.Trim() } : tab;

    /// <summary>Mirrors the tabs after every login cards pass from now on, and lays them out again whenever a tab's shared order
    /// or colour row changes.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.LoginsFeed.Passed += Pass;
        model.MeshUi.Replica.Changed += OnRowChanged;
        model.MeshFeed.Passed += MirrorPeers;
    }

    /// <summary>After each mesh read, every peer CLI it lists is opened as a tab here while the setting asks for it
    /// (<see cref="PeerCommands.Mirror"/>, M.ORCH-T4181). Never throws.</summary>
    private void MirrorPeers(Sidebar.MeshDashboardRead read)
    {
        try
        {
            lock (mirroring) PeerCommands.Mirror(model, read);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The mesh peers' CLIs couldn't be mirrored as tabs");
        }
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
    /// colour, its login's (null) for a cleared row. As given outside a mesh, where <see cref="Kept"/> alone lays them out.</summary>
    public IReadOnlyList<LoginTabs> Arranged(IReadOnlyList<LoginTabs> all)
    {
        if (model.MeshFeed.Last is null) return all;
        return [.. all.GroupBy(l => l.Login, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LoginTabs(g.Key, TabOrder.Arrange<TabEntry>([.. g.SelectMany(l => l.Tabs).Select(Coloured)], SessionKeyOf, SharedOrder)))];
    }

    private TabEntry Coloured(TabEntry tab) =>
        SharedColors.From(model.MeshUi.Replica.Get(SharedColors.TabKey(SessionKeyOf(tab)))) is (true, var hex) ? tab with { Color = hex } : tab;

    /// <summary>Tab <paramref name="tabId"/> was moved among its login's tabs here: its new place goes to the shared UI state
    /// (the rows <see cref="TabOrder.Moved"/> picks), so every node lays the tab out there; outside a mesh only this machine
    /// keeps it (<see cref="KeepOrder"/>).</summary>
    public void ShareOrder(string tabId)
    {
        if (model.Tabs.Get(tabId) is not { } tab || model.Tabs.LoginOf(tabId) is not { } login) return;
        KeepOrder(login);
        if (model.MeshFeed.Last is null) return;
        foreach (var (key, order) in TabOrder.Moved([.. model.Tabs.TabsFor(login).Select(SessionKeyOf)], SessionKeyOf(tab), SharedOrder))
            model.MeshUi.Replica.Edit(TabOrder.SharedKey(key), TabOrder.ValueOf(order));
        model.MeshUi.Tick();
    }

    /// <summary>Tab <paramref name="tabId"/> was given a colour of its own here, or its login's again: that goes to the shared UI
    /// state under its session key, so every node paints the tab alike; outside a mesh only this machine keeps it, in the
    /// tab's pane file.</summary>
    public void ShareColor(string tabId)
    {
        if (model.Tabs.Get(tabId) is not { } tab) return;
        if (tab.Node is null && !SavePane(tab.Id, pane => pane with { CustomColor = tab.Color }))
            OrchestratorLog.For("Dashboard").Warning("Couldn't save tab {Tab:l}'s colour to its tab file", tab.Id);
        if (model.MeshFeed.Last is null) return;
        model.MeshUi.Replica.Edit(SharedColors.TabKey(SessionKeyOf(tab)), SharedColors.ValueOf(tab.Color));
        model.MeshUi.Tick();
    }

    /// <summary>Stamps every tab of <paramref name="login"/> that runs here with a fresh, rising place in the order they are
    /// listed now, in each one's pane file, as WPF's strip does after a drag (M.ORCH-T1526).</summary>
    private void KeepOrder(string login)
    {
        var stamp = DateTime.UtcNow.Ticks;
        foreach (var tab in model.Tabs.TabsFor(login).Where(t => t.Node is null))
        {
            var order = stamp++;
            if (!SavePane(tab.Id, pane => pane with { Order = order }))
                OrchestratorLog.For("Dashboard").Warning("Couldn't save tab {Tab:l}'s new place to its tab file", tab.Id);
        }
    }

    private string? SharedOrder(string sessionKey) => TabOrder.OrderFrom(model.MeshUi.Replica.Value(TabOrder.SharedKey(sessionKey)));

    /// <summary>One pass over <paramref name="cards"/>. Never throws; tabs that couldn't be read keep the last strip.</summary>
    public void Pass(LoginCardsRead cards, DateTime nowUtc)
    {
        try
        {
            if (readTabs(cards, nowUtc) is not { } tabs) return;
            lock (mirroring) model.Tabs.Mirror(Arranged([.. tabs.Select(Kept).Select(CliWindows.Laid), .. model.Tabs.Peers.Alive(model.MeshFeed.Last?.Sources).Select(l => CliVisibility.KnowPeers(model, l)).Select(CliWindows.Laid)]));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The tabs couldn't be worked out");
        }
    }

    /// <summary>One pass now over the login cards' last read (M.ORCH-T5098): a CLI just started shows as its tab, and its page
    /// attaches, at once instead of on the next login cards pass (<see cref="Settings.OrchestratorSettings.DashboardPollSeconds"/> after the
    /// last one ended). Nothing before the first pass. Never throws.</summary>
    public void PassNow()
    {
        if (model.LoginsFeed.Last is { } cards) Pass(cards, DateTime.UtcNow);
    }

    /// <summary>Stops following the login cards' passes.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.LoginsFeed.Passed -= Pass;
        model.MeshUi.Replica.Changed -= OnRowChanged;
        model.MeshFeed.Passed -= MirrorPeers;
    }

    /// <summary>This machine's hosted CLIs and their badges as of the pass, less the undocked ones (their pane file's
    /// <see cref="PaneRequest.Undocked"/>, M.ORCH-T4870), which run on headless until docked.</summary>
    public static Func<LoginCardsRead, DateTime, IReadOnlyList<LoginTabs>?> Reader() =>
        (cards, nowUtc) =>
        {
            var badges = TermActivity.Read(nowUtc);
            var running = Running(TimeSpan.FromSeconds(cards.Settings.EngineCliListWaitSeconds)).ToList();
            // M.ORCH-T5266: CLIs opened by hand join their login's tabs; the hosted ones' pids are SideBar's own already.
            var adopted = AdoptedClis.Find(badges.Values.Select(b => b.CliPid ?? 0).Where(pid => pid > 0));
            if (adopted.Count == 0) return Build(running, badges, cards);
            var all = new Dictionary<string, TermActivityEntry>(badges, StringComparer.OrdinalIgnoreCase);
            foreach (var (id, badge) in AdoptedClis.Badges(adopted)) all[id] = badge;
            return Build([.. running, .. adopted], all, cards);
        };

    /// <summary>
    /// The docked CLIs running here, as the daemon lists them (engine.cli.list, M.ORCH-T5049): a SideBar or UiHost that starts again
    /// finds every CLI still running and shows each as its tab, whose view reattaches through /term with its scrollback replayed;
    /// none is restarted. The CliHosts' own registry when the daemon doesn't answer within <paramref name="wait"/>.
    /// </summary>
    public static IEnumerable<TermSessionRecord> Running(TimeSpan wait)
    {
        if (Engine.EngineDirect.ListClis(wait) is not { } listed)
            return TermSessions.Enumerate().Where(s => TermPaneFile.Read(s.Id)?.Undocked != true);
        return listed.Clis.Where(c => !Undocked(c.Pane)).Select(c => new TermSessionRecord
        {
            Id = c.Id, Pipe = c.Pipe, HostPid = (int)c.HostPid, Title = c.Title, Login = c.Login, Repo = c.Repo, Cwd = c.Cwd, State = c.State,
            StartedUtc = DateTime.TryParse(c.StartedUtc, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : DateTime.MinValue,
            IsMenu = c.IsMenu,
        });
    }

    private static bool Undocked(string? pane)
    {
        try { return pane is { Length: > 0 } && PaneBroker.Deserialize(pane)?.Undocked == true; }
        catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>Every running session in <paramref name="sessions"/> as a tab under its login (the global login's when it names
    /// none), by login, each login's in the order they started; its status from its badge in <paramref name="badges"/>.</summary>
    public static IReadOnlyList<LoginTabs> Build(IEnumerable<TermSessionRecord> sessions, IReadOnlyDictionary<string, TermActivityEntry> badges,
        LoginCardsRead cards)
    {
        // M.ORCH-T5463: a CLI naming no login goes under the one the global dir charges, never under a login-less (orphan) node.
        var global = cards.Snapshot.GlobalEmail ?? AdoptedClis.GlobalLogin();
        return [.. sessions.Where(s => !s.Exited && s.Id.Length > 0)
            .OrderBy(s => s.StartedUtc)
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Login) ? global : s.Login, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LoginTabs(g.Key, [.. g.Select(s => EntryOf(s, badges.GetValueOrDefault(s.Id), Locked(cards, g.Key)))]))];
    }

    /// <summary><paramref name="session"/> as the tabs slice holds it: named for its repo, else its title, else its id; with
    /// its provider when that isn't Claude (M.ORCH-T5620), a shell's being <see cref="ShellProvider"/>, so every frontend shows it as
    /// text with an input line (M.ORCH-T4889).</summary>
    public static TabEntry EntryOf(TermSessionRecord session, TermActivityEntry? badge, bool locked) =>
        new(session.Id, TabKind.Terminal, NameOf(session), TabStatusRules.StateOf(
                badge?.Activity is TermActivity.Busy or TermActivity.Paced ? TabActivity.Busy : TabActivity.Idle,
                locked, asking: badge?.Activity == TermActivity.Asking),
            null, "", Provider: ProviderOf(session.Id), Repo: session.Repo,
            AskingText: badge?.Activity == TermActivity.Asking && !string.IsNullOrWhiteSpace(badge.AskingText) ? badge.AskingText : null,
            AskingId: badge?.Activity == TermActivity.Asking ? badge.AskingId : null,
            HeldText: badge?.Activity == TermActivity.Paced ? TermActivity.HeldByPaceWord(badge.PacedUntilUtc) : null,
            // The goal its CLI works toward (M.ORCH-T5309), for the sidebar row's goal mark.
            Goal: string.IsNullOrWhiteSpace(badge?.Goal) ? null : badge.Goal);

    /// <summary>The provider a shell's tab names: a raw command line run on no login (cmd.cli.new's commandLine, M.ORCH-T4304).</summary>
    public const string ShellProvider = "Shell";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ProviderNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What session <paramref name="id"/> runs, read once from its pane file: <see cref="ShellProvider"/> for a raw command
    /// line, else its provider; null for Claude and without a pane file.</summary>
    private static string? ProviderOf(string id) =>
        Sidebar.SidebarRules.Engine(ProviderNames.GetOrAdd(id, key => TermPaneFile.Read(key) is not { } pane ? "" : pane.CommandLine is not null || pane.IsSignIn ? ShellProvider : pane.Provider));

    private static string NameOf(TermSessionRecord session) =>
        // A CLI opened by hand goes by its Claude session's name, as its window does (M.ORCH-T5266).
        AdoptedClis.IsAdopted(session.Id) && !string.IsNullOrWhiteSpace(session.Title) ? session.Title
        : !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo
        : !string.IsNullOrWhiteSpace(session.Title) ? session.Title
        : session.Id;

    private static bool Locked(LoginCardsRead cards, string login) =>
        AccountDirs.Normalize(login) is { } email && LoginLocks.For(cards.Locks, email) is not null;
}
