using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Budget;

/// <summary>
/// How much of the week one 5-hour point costs, per login (M.ORCH-T666, back for <see cref="WeeklyBind"/> by M.ORCH-T4799): learned
/// from Claude's readings in which the 5-hour percent and the week's percent rose together, within one 5-hour window of one week.
/// Claude reports whole percents and the week moves a point for every several of the 5 hours, so a window counts only once both
/// rose; one where the week didn't move is left out, which errs the ratio high (the week is taken to cost more), never low.
/// </summary>
public static class WeeklyRatio
{
    /// <summary>The 5-hour points the readings must have risen by, all windows together, before a ratio is trusted.</summary>
    public const double Min5HourRise = ReportedLimit.MinDelta;

    /// <summary>The week's points they must have risen by, without settings; the live figure is
    /// <see cref="OrchestratorSettings.WeeklyMinWeekRise"/>.</summary>
    public const double MinWeekRise = OrchestratorSettings.DefaultWeeklyMinWeekRise;

    /// <summary>Week points per 5-hour point; null until enough readings rose together (the week must have risen by
    /// <paramref name="settings"/>'s <see cref="OrchestratorSettings.WeeklyMinWeekRise"/>; null takes <see cref="MinWeekRise"/>).</summary>
    public static double? Learn(IEnumerable<UsageSample> samples, OrchestratorSettings? settings = null)
    {
        var minWeekRise = settings?.WeeklyMinWeekRise ?? MinWeekRise;
        double five = 0, week = 0;
        foreach (var window in samples.Where(s => s.WeekPercent is not null && s.WeekResetUtc is not null)
                     .GroupBy(s => (s.ResetUtc, s.WeekResetUtc)))
        {
            var ordered = window.OrderBy(s => s.AtUtc).ToList();
            // Only rises: a stale lower reading recorded late would end the window low.
            var first = ordered[0];
            var last = ordered.Aggregate(first, (best, s) => s.Percent >= best.Percent && s.WeekPercent >= best.WeekPercent ? s : best);
            var d5 = last.Percent - first.Percent;
            var dw = last.WeekPercent!.Value - first.WeekPercent!.Value;
            if (d5 <= 0 || dw <= 0) continue;
            five += d5;
            week += dw;
        }
        return five >= Min5HourRise && week >= minWeekRise ? week / five : null;
    }
}

/// <summary>
/// How fast a login's week is actually being spent (M.ORCH-T669): its week points per hour over the last <see cref="Trailing"/> of
/// Claude's readings of this week, the live burn the week's pace (<see cref="WeeklyUtilizationSeries"/>, <see cref="Pacer.WeeklyPace"/>)
/// is measured by. Null until the readings span <see cref="MinSpan"/>.
/// </summary>
public static class WeeklyBurn
{
    /// <summary>How far back the rate is read.</summary>
    public static readonly TimeSpan Trailing = TimeSpan.FromHours(24);

    /// <summary>The readings must span at least this long (one 5-hour window) to be a rate.</summary>
    public static readonly TimeSpan MinSpan = BudgetCalculator.BlockLength;

    /// <summary>Week points per hour of the week resetting at <paramref name="weekResetUtc"/>; null without enough readings.</summary>
    public static double? PerHour(IEnumerable<UsageSample> samples, DateTime? weekResetUtc, DateTime nowUtc)
    {
        if (weekResetUtc is not { } reset) return null;
        var mine = samples.Where(s => s.WeekPercent is not null && s.WeekResetUtc is { } r && Math.Abs((r - reset).TotalHours) < 1 &&
                s.AtUtc <= nowUtc && nowUtc - s.AtUtc <= Trailing)
            .OrderBy(s => s.AtUtc).ToList();
        if (mine.Count < 2 || mine[^1].AtUtc - mine[0].AtUtc < MinSpan) return null;
        // The highest reading since, not the last: a stale lower one recorded late would read as the week going backwards.
        var rose = mine.Max(s => s.WeekPercent!.Value) - mine[0].WeekPercent!.Value;
        return Math.Max(0, rose) / (mine[^1].AtUtc - mine[0].AtUtc).TotalHours;
    }
}

/// <summary>
/// Whether a login's week, not its 5-hour window, is the limit that binds it (M.ORCH-T4799, step 1 of M.ORCH-T4541): where the
/// week lands at its reset if this 5-hour window and every one after it before the weekly reset run to the 5-hour target, each
/// 5-hour point costing <see cref="Ratio"/> week points. The week binds when that passes the login's own weekly cutoff. Full
/// precision throughout: nothing here is rounded.
/// </summary>
/// <param name="WeekPercent">The week's percent now, by Claude's meter.</param>
/// <param name="Ratio">Week points per 5-hour point (<see cref="WeeklyRatio.Learn"/>).</param>
/// <param name="FiveHourPointsLeft">5-hour points left to the target in this window; 0 with no 5-hour reading.</param>
/// <param name="WindowsLeft">5-hour windows from this one's reset (now, with no 5-hour reading) to the weekly reset, a part one as its part.</param>
/// <param name="ProjectedPercent">Where the week lands at its reset, every window run to the target.</param>
/// <param name="CutoffPercent">The login's weekly cutoff (<see cref="OrchestratorSettings.WeeklyStopPercent"/>).</param>
public sealed record WeeklyBind(double WeekPercent, double Ratio, double FiveHourPointsLeft, double WindowsLeft, double ProjectedPercent,
    double CutoffPercent)
{
    /// <summary>The week would pass its cutoff before it resets: it is the limit to pace by.</summary>
    public bool Binds => ProjectedPercent > CutoffPercent;

    /// <summary>The week now plus the ratio times (the 5-hour points left to <paramref name="targetPercent"/> in this window plus
    /// the 5-hour windows left before the weekly reset times <paramref name="targetPercent"/>), against <paramref name="cutoffPercent"/>.
    /// Null, so the week does not bind, with no week reading in <paramref name="reported"/> or no ratio learned from
    /// <paramref name="samples"/> (<see cref="WeeklyRatio.Learn"/> with <paramref name="settings"/>).</summary>
    public static WeeklyBind? Projected(IEnumerable<UsageSample> samples, ReportedUsage? reported, double targetPercent, double cutoffPercent,
        DateTime nowUtc, OrchestratorSettings? settings = null)
    {
        if (ReportedUsage.Usable(reported?.Week, nowUtc) is not { } week) return null;
        if (WeeklyRatio.Learn(samples, settings) is not { } ratio) return null;
        var five = ReportedUsage.Usable(reported?.FiveHour, nowUtc);
        var pointsLeft = five is null ? 0 : Math.Max(0, targetPercent - five.Percent);
        var windowsLeft = Math.Max(0, (week.ResetUtc - (five?.ResetUtc ?? nowUtc)).TotalHours) / BudgetCalculator.BlockLength.TotalHours;
        var projected = week.Percent + ratio * (pointsLeft + windowsLeft * targetPercent);
        return new WeeklyBind(week.Percent, ratio, pointsLeft, windowsLeft, projected, cutoffPercent);
    }
}

