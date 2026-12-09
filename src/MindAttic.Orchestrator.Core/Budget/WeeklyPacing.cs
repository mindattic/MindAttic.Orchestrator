namespace MindAttic.Orchestrator.Budget;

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

