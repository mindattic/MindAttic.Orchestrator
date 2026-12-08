using System.Globalization;
using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Ui.Dashboard.Logins;

/// <summary>
/// The utilization charts as series any UI can draw (M.ORCH-T3681; the drawing rules are M.ORCH-T531's 5-hour chart and
/// M.ORCH-T1403's weekly one). The target is a level line in the accent labelled 'NN% target'; the pace line reaches it exactly
/// at the reset (straight on the linear profile, the front-loaded curve otherwise, M.ORCH-T234); the window's own line is Bad on
/// each stretch that ended above the pace and Good below; and, dotted, where the recent rate ends up by the reset, Bad past
/// 100%, Warn past the target, else Good. Between windows it's the last one as it ended, labelled 'ended NN%' with no
/// projection, or with none on record just the empty axis (M.ORCH-T502). The 5-hour chart alone has an idle form (M.ORCH-T629,
/// M.ORCH-T787), labelled 'idle NN%' against the target only, and an unknown form, the target line only (M.ORCH-T1669).
/// <paramref name="compact"/> (M.ORCH-T1814, the chart under each CLI since M.ORCH-T1887) is the same lines with one label only:
/// the percent the window is predicted to end at.
/// </summary>
public static class LoginCharts
{
    /// <summary>The 5-hour window's series for <paramref name="u"/>.</summary>
    public static ChartSeries FiveHour(Utilization u, bool compact = false) => Compact(FullFiveHour(u), u, compact);

    /// <summary>The weekly window's series for <paramref name="u"/>: the 5-hour rules without the idle and unknown forms.</summary>
    public static ChartSeries Weekly(Utilization u, bool compact = false) => Compact(FullWeekly(u), u, compact);

    private static ChartSeries Compact(ChartSeries data, Utilization u, bool compact)
    {
        if (!compact) return data;
        return data with
        {
            EndLabel = null,
            Projection = data.Projection is { } p ? p with { Label = Formatting.FiveHourPercent(u.ProjectedEndPercent) } : null,
            ReferenceLines = data.ReferenceLines is { } lines ? [.. lines.Select(l => l with { Label = null })] : null,
        };
    }

    private static ChartSeries FullFiveHour(Utilization u)
    {
        // No window running and none on record: just the empty axis; the caption says the next starts with the next prompt.
        if (u.Ended && u.Actual.Count == 0) return new ChartSeries(u.StartUtc, u.EndUtc, []);
        var target = Target(u);
        // A window with no percent yet (M.ORCH-T1669): the target line only, no point.
        if (u.Unknown) return new ChartSeries(u.StartUtc, u.EndUtc, [], ReferenceLines: [target]);
        // Nothing running on the login (M.ORCH-T629): its readings, toned against the target alone.
        if (u.Idle)
            return new ChartSeries(u.StartUtc, u.EndUtc,
                [.. u.Actual.Select(p => new ChartPoint(p.AtUtc, p.Percent, p.Percent > u.TargetPercent ? ChartTone.Bad : ChartTone.Good))],
                $"idle {Formatting.FiveHourPercent(u.NowPercent)}", ReferenceLines: [target]);
        return Running(u, target);
    }

    private static ChartSeries FullWeekly(Utilization u)
    {
        if (u.Ended && u.Actual.Count == 0) return new ChartSeries(u.StartUtc, u.EndUtc, []);
        return Running(u, Target(u));
    }

    private static ChartReferenceLine Target(Utilization u) =>
        Level(u.StartUtc, u.EndUtc, u.TargetPercent, ChartTone.Accent, string.Create(CultureInfo.CurrentCulture, $"{u.TargetPercent:0}% target"));

    private static ChartSeries Running(Utilization u, ChartReferenceLine target)
    {
        var pace = Curve(u.StartUtc, u.EndUtc, u.PaceAt, steps: u.Curved ? 60 : 1);

        // The window so far, each stretch toned by whether it ended above the pace line, ending at now.
        var points = u.Actual.Select(p => new ChartPoint(p.AtUtc, p.Percent, PaceTone(u, p.AtUtc, p.Percent))).ToList();
        var now = new ChartPoint(u.NowUtc, u.NowPercent, PaceTone(u, u.NowUtc, u.NowPercent));
        if (points.Count == 0 || u.NowUtc > points[^1].AtUtc) points.Add(now);
        else if (u.NowUtc == points[^1].AtUtc) points[^1] = now;

        // The last window, between windows: where it ended, and no projection, since nothing more will be spent in it.
        if (u.Ended)
            return new ChartSeries(u.StartUtc, u.EndUtc, points, $"ended {Formatting.FiveHourPercent(u.NowPercent)}",
                ReferenceLines: [target, pace]);

        return new ChartSeries(u.StartUtc, u.EndUtc, points, $"now {Formatting.FiveHourPercent(u.NowPercent)}",
            new ChartProjection(u.EndUtc, u.ProjectedEndPercent, LandingTone(u), $"{Formatting.FiveHourPercent(u.ProjectedEndPercent)} at reset"),
            [target, pace]);
    }

    private static ChartTone PaceTone(Utilization u, DateTime atUtc, double percent) => percent > u.PaceAt(atUtc) ? ChartTone.Bad : ChartTone.Good;

    /// <summary>Where the projection lands: Bad past 100%, Warn past the target, else Good.</summary>
    public static ChartTone LandingTone(Utilization u) =>
        u.ProjectedEndPercent > 100 ? ChartTone.Bad : u.ProjectedEndPercent > u.TargetPercent ? ChartTone.Warn : ChartTone.Good;

    /// <summary>A horizontal line at <paramref name="percent"/> across the span.</summary>
    public static ChartReferenceLine Level(DateTime fromUtc, DateTime toUtc, double percent, ChartTone? tone = null, string? label = null) =>
        new([new(fromUtc, percent), new(toUtc, percent)], tone, ChartDash.Solid, 1, label);

    /// <summary><paramref name="percentAt"/> sampled <paramref name="steps"/> times across the span, dashed: a straight line
    /// needs 1 step, a curve about 60.</summary>
    public static ChartReferenceLine Curve(DateTime fromUtc, DateTime toUtc, Func<DateTime, double> percentAt, int steps = 60)
    {
        steps = Math.Max(1, steps);
        var points = new ChartPoint[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var at = fromUtc + (toUtc - fromUtc) * ((double)i / steps);
            points[i] = new(at, percentAt(at));
        }
        return new(points, null, ChartDash.Dashed, 1.5);
    }
}
