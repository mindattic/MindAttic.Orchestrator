using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sessions;

/// <summary>One CLI Quick Load All resumes: its pane, its saved tab, whether it was just reopened (so it's waited on before it's
/// typed into) and whether it outlived the last run (M.ORCH-T2069: only its modes back).</summary>
public sealed record QuickLoadTarget<TPane>(TPane Pane, RestoreTab Tab, bool Reopened, bool Alive) where TPane : class;

/// <summary>
/// Which panes Quick Load All resumes, in the save state's tab order (M.ORCH-T3690): each saved tab is its open pane, else its
/// parked stub resumed in place (M.ORCH-T2073), else a reopened one; a tab that can't be had is skipped. A saved Launcher menu is
/// never a target. The pane that was on screen is <see cref="Shown"/>. With <c>alive</c> (the start's run, M.ORCH-T2069) a pane in
/// it is <see cref="QuickLoadTarget{TPane}.Alive"/>, and any other counts as reopened.
/// </summary>
public sealed class QuickLoadPlan<TPane> where TPane : class
{
    private QuickLoadPlan(IReadOnlyList<QuickLoadTarget<TPane>> targets, TPane? shown, int reopened, int alreadyOpen)
    {
        Targets = targets;
        Shown = shown;
        Reopened = reopened;
        AlreadyOpen = alreadyOpen;
    }

    /// <summary>The CLIs to resume, in the save state's order.</summary>
    public IReadOnlyList<QuickLoadTarget<TPane>> Targets { get; }

    /// <summary>The pane of the tab that was on screen; null when it wasn't had.</summary>
    public TPane? Shown { get; }

    /// <summary>How many tabs came back (parked ones resumed and closed ones reopened).</summary>
    public int Reopened { get; }

    /// <summary>How many targets were already open.</summary>
    public int AlreadyOpen { get; }

    /// <summary>Plans <paramref name="state"/>: <paramref name="openPaneOf"/> finds a tab's open pane, <paramref name="resumeParked"/>
    /// resumes its parked stub and returns it (null when there is none or it didn't resume), <paramref name="reopen"/> opens it anew
    /// (null when it didn't open). Each is called only when the one before it had nothing.</summary>
    public static QuickLoadPlan<TPane> Build(RestoreState state, IReadOnlySet<TPane>? alive, Func<RestoreTab, TPane?> openPaneOf,
        Func<RestoreTab, TPane?> resumeParked, Func<RestoreTab, TPane?> reopen)
    {
        ArgumentNullException.ThrowIfNull(state);
        var auto = alive is not null;
        var targets = new List<QuickLoadTarget<TPane>>();
        TPane? shown = null;
        var reopened = 0;
        var alreadyOpen = 0;
        for (var i = 0; i < state.Tabs.Count; i++)
        {
            var tab = state.Tabs[i];
            var pane = openPaneOf(tab);
            var isNew = false;
            if (pane is null && resumeParked(tab) is { } stub)
            {
                pane = stub;
                isNew = true;
                reopened++;
            }
            if (pane is null)
            {
                if (reopen(tab) is not { } opened) continue;
                pane = opened;
                isNew = true;
                reopened++;
            }
            if (state.SelectedTab == i) shown = pane;
            if (!tab.Request.IsMenu)
            {
                targets.Add(new(pane, tab, isNew || auto && !alive!.Contains(pane), auto && alive!.Contains(pane)));
                if (!isNew) alreadyOpen++;
            }
        }
        return new(targets, shown, reopened, alreadyOpen);
    }
}
