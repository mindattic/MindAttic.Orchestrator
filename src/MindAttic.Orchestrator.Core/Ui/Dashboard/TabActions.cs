using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// A CLI tab's close, rename and reorder without a window (M.ORCH-T4034): close ends the tab's hosted session on this machine
/// (<see cref="TermHostKill"/>, as the WPF tab's X does) and drops it from <see cref="TabsModel"/>; rename sets its title there
/// and reorder its place among its login's tabs.
/// The tabs slice publishes either. The page asks before a close, so this closes at once; the WPF host handles both commands
/// with its own panes instead, and a peer machine's tab is its own host's to close.
/// </summary>
public static class TabActions
{
    /// <summary>Handles <see cref="CloseTabCommand"/> and <see cref="RenameTabCommand"/> on <paramref name="commands"/>.</summary>
    internal static void Add(DashboardCommands commands, DashboardModel model)
    {
        commands.Handle<CloseTabCommand, bool>(CloseTabCommand.Name, (p, ct) => Task.Run(() => Close(model.Tabs, p.TabId), ct));
        commands.Handle<RenameTabCommand, bool>(RenameTabCommand.Name, p => model.Tabs.Rename(p.TabId, p.Title.Trim()));
        commands.Handle<ReorderTabCommand, bool>(ReorderTabCommand.Name, p => Reorder(model.Tabs, p.TabId, p.After, p.Before));
        commands.Handle<RestartTabCommand, bool>(RestartTabCommand.Name, (p, _) => RestartAsync(model.Tabs, p.TabId, restart: target => Restart(model, target)));
    }

    /// <summary>Ends tab <paramref name="tabId"/>'s session (<paramref name="session"/> finds it, <paramref name="kill"/> ends it;
    /// <see cref="TermSessions.Get(string, string?)"/> and <see cref="TermHostKill.Kill"/> by default) and drops the tab; false,
    /// with why logged, when there's no such tab, it runs on a peer machine or its host couldn't be ended (the tab stays then).
    /// A tab whose session is gone already just closes.</summary>
    public static bool Close(TabsModel tabs, string tabId, Func<string, TermSessionRecord?>? session = null, Func<TermSessionRecord, bool>? kill = null)
    {
        var log = OrchestratorLog.For("Dashboard");
        bool No(string why)
        {
            log.Warning("Close tab {Tab:l}: not closed: {Why:l}", tabId, why);
            return false;
        }
        if (tabs.Get(tabId) is not { } tab) return No("no such tab");
        if (tab.Node is not null) return No($"it runs on {tab.Node}, whose host closes it");
        if ((session ?? (id => TermSessions.Get(id)))(tabId) is { } running && !(kill ?? TermHostKill.Kill)(running))
            return No("its host couldn't be ended");
        return tabs.Close(tabId);
    }

    /// <summary>Moves tab <paramref name="tabId"/> within its own login's tabs (M.ORCH-T4079), as dragging it along the WPF strip
    /// does: after tab <paramref name="afterTabId"/>, else before tab <paramref name="beforeTabId"/>, else last. False when there's
    /// no such tab or the neighbour isn't one of that login's other tabs.</summary>
    public static bool Reorder(TabsModel tabs, string tabId, string? afterTabId = null, string? beforeTabId = null) =>
        tabs.LoginOf(tabId) is { } login && tabs.Move(tabId, login, afterTabId, beforeTabId);

    /// <summary>Restarts tab <paramref name="tabId"/>'s CLI on the same login, resuming the same session (M.ORCH-T4045), the way
    /// <c>orchestrator restart</c> and the gateway's restart do: its TermHost's pid names it, else the folder it runs in.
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
