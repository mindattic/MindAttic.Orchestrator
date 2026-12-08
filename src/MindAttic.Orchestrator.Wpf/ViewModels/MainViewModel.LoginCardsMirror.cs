using MindAttic.Orchestrator.Ui.Dashboard.Logins;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// Every login tab's card and charts put into the dashboard model's <see cref="LoginCardsModel"/> (M.ORCH-T4002), so the logins and
/// charts slices carry the figures the tab strip, the login list and the person page draw: the live 5-hour and weekly readings and
/// resets, the tab's colour, sign-in, lock and off state, its plan and org, and its charts against the cutoffs it stops at.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Puts each login tab's card and charts into <see cref="DashboardModel.Logins"/>, once a refresh has applied every tab.</summary>
    private void MirrorLoginCards()
    {
        if (!IsGlobalTab) { Root.MirrorLoginCards(); return; }
        var global = workspace?.GlobalEmail ?? "";
        var tabs = loginTabs.ToList();
        dashboard.Logins.Update([.. tabs.Select(t => t.LoginCardOf(t.ScopeEmail ?? global))],
            [.. tabs.Select(t => t.LoginChartOf(t.ScopeEmail ?? global))]);
    }

    /// <summary>This tab's login's card as the strip and the login list show it.</summary>
    private LoginCard LoginCardOf(string email) =>
        new(email, TabFaceTitle, TabColorHex, IsTabSignedIn, IsTabLocked, IsTabDisabled,
            new UsageWindow(FiveHourUsed, FiveHourResetUtc), new UsageWindow(WeekUsed, WeekReset), OwnPlan, OwnRow?.Org);

    /// <summary>This tab's login's charts as the person page draws them, with the cutoffs its tab stops at.</summary>
    private LoginChart LoginChartOf(string email) =>
        LoginCardsModel.Chart(email, Utilization, ShowsClaudeMeters ? WeeklyUtilization : null, ShowsFiveHourChart, Root.cutoffs,
            fiveHourFallback: (int)Root.paceTargetPercent, weeklyFallback: Root.weeklyStopPercent)
            with { FiveHourCutoffPercent = FiveHourCutoff, WeeklyCutoffPercent = WeeklyCutoff };
}
