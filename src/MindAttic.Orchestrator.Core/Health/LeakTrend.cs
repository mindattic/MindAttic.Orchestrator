namespace MindAttic.Orchestrator.Health;

/// <summary>Whether a machine-health figure (a working set in MB, a handle count) is growing like a leak: the least-squares slope per
/// day over (time, value) points, and a test of that slope against a growth-per-day line (M.ORCH-T3185). Pure: no clock, no I/O.</summary>
public static class LeakTrend
{
    /// <summary>The shortest span of points a slope is worth reading over; a shorter one reads as noise and gives no answer.</summary>
    public static readonly TimeSpan MinimumSpan = TimeSpan.FromDays(1);

    /// <summary>The least-squares slope of <paramref name="points"/> in value units per day, or null with fewer than two points or
    /// points spanning under a day (or any non-finite value).</summary>
    public static double? SlopePerDay(IReadOnlyList<(DateTime Time, double Value)> points) => SlopePerDay(points, MinimumSpan);

    /// <summary>The same slope, read over points spanning at least <paramref name="minimumSpan"/> instead of a day: a soak of a few
    /// hours (M.ORCH-T3152) judges its long-running processes over a shorter window.</summary>
    public static double? SlopePerDay(IReadOnlyList<(DateTime Time, double Value)> points, TimeSpan minimumSpan)
    {
        if (points is null || points.Count < 2) return null;
        var min = points.Min(p => p.Time);
        var max = points.Max(p => p.Time);
        if (max - min < minimumSpan || max == min) return null;
        if (points.Any(p => double.IsNaN(p.Value) || double.IsInfinity(p.Value))) return null;

        var n = points.Count;
        var xs = points.Select(p => (p.Time - min).TotalDays).ToArray();
        var meanX = xs.Average();
        var meanY = points.Average(p => p.Value);
        double sxy = 0, sxx = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = xs[i] - meanX;
            sxy += dx * (points[i].Value - meanY);
            sxx += dx * dx;
        }
        return sxx <= 0 ? null : sxy / sxx;
    }

    /// <summary>True when the slope reaches <paramref name="thresholdPerDay"/> (to a part in a billion, so a line sitting exactly on it is not lost to rounding); false when it doesn't or the points give no slope
    /// (see <see cref="SlopePerDay"/>), and always false for a threshold of 0 or less (the test is off).</summary>
    public static bool IsLeaking(IReadOnlyList<(DateTime Time, double Value)> points, double thresholdPerDay)
    {
        if (!(thresholdPerDay > 0)) return false;
        var slope = SlopePerDay(points);
        return slope is not null && slope.Value >= thresholdPerDay * (1 - 1e-9);
    }
}
