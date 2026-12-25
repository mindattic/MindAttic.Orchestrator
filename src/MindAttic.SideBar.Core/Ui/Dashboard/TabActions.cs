using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;
using MindAttic.SideBar.Ui.Dashboard.Tabs;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// A CLI tab's close, rename and reorder without a window (M.ORCH-T4034): close ends the tab's hosted session on this machine
/// (<see cref="CliHostKill"/>, as the WPF tab's X does) and drops it from <see cref="TabsModel"/>; rename sets its title there
/// and reorder its place among its login's tabs, which its pane file keeps (M.ORCH-T4227) and in a mesh the shared UI state too
/// (<see cref="TabsFeed.ShareOrder"/>).
/// The tabs slice publishes either. The page asks before a close, so this closes at once; the WPF host handles both commands
/// with its own panes instead, and closing a peer machine's tab only stops showing it here.
/// </summary>
public static class TabActions
{
    /// <summary>Handles <see cref="CloseTabCommand"/> and <see cref="RenameTabCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<CloseTabCommand, bool>(CloseTabCommand.Name, (p, ct) => Task.Run(() => ParkedClis.Forget(p.TabId) || Close(model.Tabs, p.TabId), ct));
        // Renamed here, the CLI is told too; renamed in the CLI, its node follows (M.ORCH-T5247).
        commands.Handle<RenameTabCommand, bool>(RenameTabCommand.Name, p => CliTitles.Rename(model, p.TabId, p.Title));
        CliTitles.Watch(model);
        commands.Handle<ReorderTabCommand, bool>(ReorderTabCommand.Name, p =>
        {
            if (!Reorder(model.Tabs, p.TabId, p.After, p.Before)) return false;
            model.TabsFeed.ShareOrder(p.TabId);
            return true;
        });
        commands.Handle<RestartTabCommand, bool>(RestartTabCommand.Name, (p, _) => RestartAsync(model.Tabs, p.TabId, restart: target => Restart(model, target)));
        commands.Handle<MoveTabCommand, bool>(MoveTabCommand.Name, (p, ct) =>
            NewCli.IsPeer(model, p.ToNode) ? Task.FromResult(RefuseToNode(p)) : MoveHereAsync(model, p));
        commands.Declare<SetTabColourCommand, bool>(SetTabColourCommand.Name, "a CLI tab's Change Color (PaneColorMenu)", PreferencesModel.TabColourProblems);
        commands.Handle<SetTabColourCommand, bool>(SetTabColourCommand.Name, p => Recolor(model, p.TabId, p.Colour));
    }

    /// <summary>Moves tab <paramref name="p"/>'s CLI to another login on this machine without a window (M.ORCH-T4080), as
    /// <c>orchestrator move</c> does: its Launcher tab restarts it there at its next idle point, keeping its session. False, with
    /// why logged, for no such tab, a peer machine's tab, no running session, or a move refused; the CLI stays as it is then.</summary>
    private static async Task<bool> MoveHereAsync(DashboardModel model, MoveTabCommand p)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("Move tab {Tab:l} to {Login:l}: not moved: {Why:l}", p.TabId, p.ToLogin, why);
            return false;
        }
        if (model.Tabs.Get(p.TabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null) return No($"it runs on {tab.Node}, whose host moves it");
        if (TermSessions.Get(p.TabId) is not { } running) return No("its session isn't running here");
        var target = running.HostPid > 0 ? running.HostPid.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.IsNullOrWhiteSpace(running.Cwd) ? null : running.Cwd.Trim();
        if (target is null) return No("it has no host or folder to name");
        var move = AccountMove.Default(store: model.Store);
        var now = DateTime.UtcNow;
        var found = AccountMove.Find(move.Live(new HostSessionScanner(model.Aggregator.Options).Scan(), now), target);
        if (found.Count != 1) return No(found.Count == 0 ? $"no live Claude CLI is {target}" : $"{found.Count} Claude CLIs run in {target}");
        var to = MoveEmail(move.TargetsFor(move.CurrentLogin(found[0])), LoginLook.GlobalEmail(move.Dirs), p.ToLogin);
        var result = await move.MoveAsync(found[0], to, now, repo: tab.Repo).ConfigureAwait(false);
        if (!result.Ok) return No(result.Message);
        log.Information("Move tab {Tab:l} to {Login:l}: {Message:l}", p.TabId, p.ToLogin, result.Message);
        return true;
    }

    /// <summary>The email <see cref="AccountMove.MoveAsync"/> takes for a move to <paramref name="toLogin"/>: null, the global
    /// login, when the first of <paramref name="targets"/> it names is the global one (signed in as <paramref name="globalEmail"/>),
    /// as WPF's handler matches its move targets (M.ORCH-T4115); <paramref name="toLogin"/> itself otherwise.</summary>
    internal static string? MoveEmail(IReadOnlyList<MoveTarget> targets, string? globalEmail, string toLogin) =>
        targets.FirstOrDefault(t => string.Equals(t.IsGlobal ? globalEmail : t.Email, toLogin, StringComparison.OrdinalIgnoreCase)) is { IsGlobal: true }
            ? null : toLogin;

    /// <summary>A CLI stays on the machine whose UI started it (owner, 2026-12-12, M.ORCH-T4891): a tab moves among this machine's
    /// logins only, never to another machine. Always false, logged.</summary>
    private static bool RefuseToNode(MoveTabCommand p)
    {
        OrchestratorLog.For("Dashboard").Warning("Move tab {Tab:l} to {Login:l} on {Machine:l}: not moved: a CLI runs on the machine whose UI started it",
            p.TabId, p.ToLogin, p.ToNode);
        return false;
    }

    /// <summary>Moves tab <paramref name="p"/>'s CLI to its login on mesh machine <see cref="MoveTabCommand.ToNode"/> (M.ORCH-T4080):
    /// that machine starts a CLI in the tab's repo on the login first (<see cref="PeerCommands.StartAsync"/>, its answer under the
    /// login in the sidebar), and only once it has does the tab here close (<paramref name="close"/>; <see cref="Close"/> by
    /// default). So a machine that refuses, no gateway to it, or a link that drops leaves the CLI here untouched and comes back
    /// false; a tab that won't close after the start stays open here, logged, and comes back true. False too, with nothing
    /// started, for no such tab, a peer machine's tab, a chat page, a CLI that is working or asking, or a tab with no repo.
    /// The new CLI starts fresh: the session's conversation stays on this machine.</summary>
    public static async Task<bool> MoveToNodeAsync(DashboardModel model, MoveTabCommand p, CancellationToken ct,
        Func<GatewayRemote, PeerCommands.IPeerGateway>? gateway = null, Func<string, bool>? close = null)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("Move tab {Tab:l} to {Login:l} on {Machine:l}: not moved: {Why:l}", p.TabId, p.ToLogin, p.ToNode, why);
            return false;
        }
        if (string.IsNullOrWhiteSpace(p.ToNode)) return No("no machine is named");
        if (model.Tabs.Get(p.TabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null) return No($"it runs on {tab.Node}, whose host moves it");
        if (tab.Kind != TabKind.Terminal) return No("a chat page doesn't start on another machine yet");
        if (tab.Status is TabState.Busy or TabState.Asking) return No("its CLI is working; move it once it's idle");
        if (string.IsNullOrWhiteSpace(tab.Repo)) return No("its repo isn't known");
        if (!await PeerCommands.StartAsync(model, new StartOnPeerCommand(p.ToNode, p.ToLogin, tab.Repo), ct, gateway).ConfigureAwait(false))
            return No("that machine didn't start it, so it stays here");
        if (!(close ?? (id => Close(model.Tabs, id)))(p.TabId))
            log.Warning("Move tab {Tab:l} to {Login:l} on {Machine:l}: started there, but the tab here didn't close, so it runs on both",
                p.TabId, p.ToLogin, p.ToNode);
        else log.Information("Move tab {Tab:l}: started in {Repo:l} on {Login:l} on {Machine:l} and closed here", p.TabId, tab.Repo, p.ToLogin, p.ToNode);
        return true;
    }

    /// <summary>Ends tab <paramref name="tabId"/>'s session (<paramref name="session"/> finds it, <paramref name="kill"/> ends it;
    /// <see cref="TermSessions.Get(string, string?)"/> and <see cref="CliHostKill.Kill"/> by default) and drops the tab; false,
    /// with why logged, when there's no such tab or its host couldn't be ended (the tab stays then).
    /// A tab whose session is gone already just closes. A peer machine's CLI opened here (M.ORCH-T4131) only stops being shown
    /// here, as closing WPF's mirrored tab does: it leaves <see cref="TabsModel.Peers"/> and the tabs, and its CLI runs on.</summary>
    public static bool Close(TabsModel tabs, string tabId, Func<string, TermSessionRecord?>? session = null, Func<TermSessionRecord, bool>? kill = null)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("Close tab {Tab:l}: not closed: {Why:l}", tabId, why);
            return false;
        }
        if (tabs.Get(tabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null)
        {
            tabs.Peers.Close(tabId);
            return tabs.Close(tabId);
        }
        // A CLI opened by hand (M.ORCH-T5266) is linked both ways too: closing its node ends it.
        if (AdoptedClis.PidOf(tabId) is { } adopted)
            return EndAdopted(adopted) ? tabs.Close(tabId) : No("the CLI opened by hand couldn't be ended");
        if ((session ?? (id => TermSessions.Get(id)))(tabId) is { } running && !(kill ?? StopThroughEngine)(running))
            return No("its host couldn't be ended");
        return tabs.Close(tabId);
    }

    /// <summary>Ends the Claude CLI <paramref name="pid"/> and everything under it, when it is still a <c>claude</c> process;
    /// true when it is gone.</summary>
    private static bool EndAdopted(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            if (!AdoptedClis.IsClaude(process.ProcessName) && !AdoptedClis.IsClaude(process.ProcessName + ".exe")) return true;
            MindAttic.SideBar.Sessions.ProcessReaper.LogEnding("TabActions (closing an adopted CLI's tab)", process);
            process.Kill(entireProcessTree: true);
            return process.WaitForExit(5000);
        }
        catch (ArgumentException) { return true; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "Ending CLI {Pid} (opened by hand) failed", pid);
            return false;
        }
    }

    /// <summary>Has the daemon end <paramref name="session"/>'s CLI (engine.cli.stop, M.ORCH-T5045): only the daemon stops a CLI.
    /// False, logged, when it couldn't or doesn't answer.</summary>
    private static bool StopThroughEngine(TermSessionRecord session)
    {
        try
        {
            var stopped = Task.Run(() => Engine.EngineDirect.CallAsync<Engine.Contract.EngineCliStopped>(Engine.Contract.EngineMethodNames.CliStop,
                new Engine.Contract.EngineCliStopParams(session.Id), "uihost")).GetAwaiter().GetResult();
            if (!stopped.Ok) OrchestratorLog.For("Dashboard").Warning("The daemon didn't end {Id:l}: {Why:l}", session.Id, stopped.Message);
            return stopped.Ok;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException
            or System.Net.WebSockets.WebSocketException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            OrchestratorLog.For("Dashboard").Warning("The daemon didn't end {Id:l}: {Why:l}", session.Id, ex.Message);
            return false;
        }
    }

    /// <summary>Moves tab <paramref name="tabId"/> within its own login's tabs (M.ORCH-T4079), as dragging it along the WPF strip
    /// does: after tab <paramref name="afterTabId"/>, else before tab <paramref name="beforeTabId"/>, else last. False when there's
    /// no such tab or the neighbour isn't one of that login's other tabs.</summary>
    public static bool Reorder(TabsModel tabs, string tabId, string? afterTabId = null, string? beforeTabId = null) =>
        tabs.LoginOf(tabId) is { } login && tabs.Move(tabId, login, afterTabId, beforeTabId);

    /// <summary>Gives tab <paramref name="tabId"/> the colour <paramref name="colour"/> ("#RRGGBB") of its own, or its login's
    /// again (null), as Change Color on a WPF CLI tab does (M.ORCH-T4103): the tabs slice holds it and in a mesh so does the shared
    /// UI state (<see cref="TabsFeed.ShareColor"/>), so every node paints the tab alike. False when there's no such tab or the
    /// colour is the one it has.</summary>
    public static bool Recolor(DashboardModel model, string tabId, string? colour)
    {
        if (!model.Tabs.Recolor(tabId, LoginLook.CleanColor(colour))) return false;
        model.TabsFeed.ShareColor(tabId);
        return true;
    }

    /// <summary>Restarts tab <paramref name="tabId"/>'s CLI on the same login, resuming the same session (M.ORCH-T4045), the way
    /// <c>orchestrator restart</c> and the gateway's restart do: its CliHost's pid names it, else the folder it runs in.
    /// <paramref name="session"/> finds the session (<see cref="TermSessions.Get(string, string?)"/> by default) and
    /// <paramref name="restart"/> restarts the CLI a target names. False, with why logged, for no such tab, a peer machine's tab, no
    /// running session, or a restart refused.</summary>
    public static async Task<bool> RestartAsync(TabsModel tabs, string tabId, Func<string, TermSessionRecord?>? session = null,
        Func<string, Task<AccountMoveResult>>? restart = null)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("Restart tab {Tab:l}: not restarted: {Why:l}", tabId, why);
            return false;
        }
        if (tabs.Get(tabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null) return No($"it runs on {tab.Node}, whose host restarts it");
        if ((session ?? (id => TermSessions.Get(id)))(tabId) is not { } running) return No("its session isn't running here");
        var target = running.HostPid > 0 ? running.HostPid.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.IsNullOrWhiteSpace(running.Cwd) ? null : running.Cwd.Trim();
        if (target is null) return No("it has no host or folder to name");
        var result = await (restart ?? (_ => Task.FromResult(new AccountMoveResult(false, "no restart"))))(target).ConfigureAwait(false);
        if (!result.Ok) return No(result.Message);
        log.Information("Restart tab {Tab:l}: {Message:l}", tabId, result.Message);
        return true;
    }

    /// <summary>Restarts CLI tab <paramref name="tabId"/> as its terminal page's Restart session does: on the same login, at its next
    /// idle point, resuming its session; whether it was asked.</summary>
    internal static Task<bool> RestartTab(DashboardModel model, string tabId) =>
        RestartAsync(model.Tabs, tabId, restart: target => Restart(model, target));

    /// <summary>Restarts the one live Claude CLI <paramref name="target"/> names (<see cref="AccountMove.Find"/>).</summary>
    private static async Task<AccountMoveResult> Restart(DashboardModel model, string target)
    {
        var move = AccountMove.Default(store: model.Store);
        var now = DateTime.UtcNow;
        var found = AccountMove.Find(move.Live(new HostSessionScanner(model.Aggregator.Options).Scan(), now), target);
        return found.Count == 1 ? await move.RestartAsync(found[0], now).ConfigureAwait(false)
            : new(false, found.Count == 0 ? $"no live Claude CLI is {target}" : $"{found.Count} Claude CLIs run in {target}");
    }
}
