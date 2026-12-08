using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// A CLI tab's close and rename without a window (M.ORCH-T4034): close ends the tab's hosted session on this machine
/// (<see cref="TermHostKill"/>, as the WPF tab's X does) and drops it from <see cref="TabsModel"/>; rename sets its title there.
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
}
