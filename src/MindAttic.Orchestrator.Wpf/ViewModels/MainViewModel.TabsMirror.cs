using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using PaneActivity = MindAttic.Orchestrator.Ui.Dashboard.Tabs.TabActivity;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The CLI tab strip mirrored into the dashboard model's <see cref="TabsModel"/> (M.ORCH-T3778): every login's tabs in the order
/// <see cref="SyncTerminals"/> lays them out, each with its name, its own colour, provider, repo, the machine it streams from and
/// its status, so the tabs slice reflects the live strip. Opened, closed, moved, reordered tabs follow on each sync; a rename, a
/// Change Color, a badge or a lock follows on the next UI turn.
/// </summary>
public sealed partial class MainViewModel
{
    private int tabsMirrorQueued;

    /// <summary>Follows what changes a tab without a sync: a rename or Change Color (<see cref="TerminalsViewModel.Changed"/>) and
    /// any pane's badges. The global login's tab only.</summary>
    private void WatchTabsMirror()
    {
        AllTerminals.Changed += QueueTabsMirror;
        TerminalPaneViewModel.BadgesChanged += QueueTabsMirror;
        TerminalPaneViewModel.PresumptionChanged += QueueTabsMirror;
    }

    /// <summary>One mirror on the UI thread, however many changes asked for it.</summary>
    private void QueueTabsMirror()
    {
        if (Interlocked.Exchange(ref tabsMirrorQueued, 1) == 1) return;
        OnUiThread(() =>
        {
            Interlocked.Exchange(ref tabsMirrorQueued, 0);
            MirrorTabs();
        });
    }

    /// <summary>Puts each login tab's CLI tabs, in their order, into <see cref="DashboardModel.Tabs"/>.</summary>
    private void MirrorTabs()
    {
        if (!IsGlobalTab) { Root.MirrorTabs(); return; }
        var global = workspace?.GlobalEmail ?? "";
        dashboard.Tabs.Mirror(loginTabs.Select(t => new LoginTabs(t.ScopeEmail ?? global,
            [.. t.Terminals.Panes.Select(p => TabEntryOf(p, t.IsTabLocked))])));
    }

    /// <summary><paramref name="pane"/> as the tabs slice holds it; its id is its TermHost session's, else the other machine's
    /// session it streams, else its own for as long as it lives.</summary>
    internal static TabEntry TabEntryOf(TerminalPaneViewModel pane, bool locked = false) =>
        new(pane.TermId ?? pane.Remote?.Key ?? MirrorIdOf(pane), TabKind.Terminal, pane.Name, StateOf(pane, locked), pane.Request.CustomColor,
            "", pane.RemoteNode, pane.Request.Provider, pane.Request.Repo);

    /// <summary>The tab's one status: ended is disabled; else asking, a goal, busy or idle as its badges read; a locked login wins.</summary>
    internal static TabState StateOf(TerminalPaneViewModel pane, bool locked = false) =>
        TabStatusRules.StateOf(pane.Ended ? PaneActivity.Disabled
                : pane.ShowsPaneBusyBadge || pane.ShowsPaneGoalBadge ? PaneActivity.Busy : PaneActivity.Idle,
            locked, asking: pane.ShowsPaneAskingBadge, goal: pane.ShowsPaneGoalBadge);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TerminalPaneViewModel, string> MirrorIds = new();

    private static string MirrorIdOf(TerminalPaneViewModel pane) => MirrorIds.GetValue(pane, _ => Guid.NewGuid().ToString("N"));
}
