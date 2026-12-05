using MindAttic.Orchestrator.Health;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3185: the leak slope per day and its flag, from seeded points.</summary>
public sealed class LeakTrendTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static List<(DateTime Time, double Value)> Line(double perDay, double start, int hours, int stepHours = 1) =>
        Enumerable.Range(0, hours / stepHours + 1).Select(i => (T0.AddHours(i * stepHours), start + perDay * (i * stepHours / 24.0))).ToList();

    [Test]
    public void A_straight_line_reads_back_its_own_slope()
    {
        Assert.That(LeakTrend.SlopePerDay(Line(300, 1000, 72))!.Value, Is.EqualTo(300).Within(1e-6));
        Assert.That(LeakTrend.SlopePerDay(Line(-50, 1000, 48))!.Value, Is.EqualTo(-50).Within(1e-6));
        Assert.That(LeakTrend.SlopePerDay(Line(0, 500, 24))!.Value, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void The_slope_is_the_least_squares_fit_through_noisy_points()
    {
        // 0 -> 10, 12h -> 40, 24h -> 40, 36h -> 100: fit over days 0, .5, 1, 1.5
        var points = new List<(DateTime, double)> { (T0, 10), (T0.AddHours(12), 40), (T0.AddHours(24), 40), (T0.AddHours(36), 100) };
        Assert.That(LeakTrend.SlopePerDay(points)!.Value, Is.EqualTo(54).Within(1e-9));
    }

    [Test]
    public void Order_of_the_points_does_not_matter()
    {
        var points = Line(120, 0, 48, 6);
        var reversed = Enumerable.Reverse(points).ToList();
        Assert.That(LeakTrend.SlopePerDay(reversed)!.Value, Is.EqualTo(LeakTrend.SlopePerDay(points)!.Value).Within(1e-9));
    }

    [Test]
    public void Under_two_points_or_under_a_days_span_gives_no_slope()
    {
        Assert.That(LeakTrend.SlopePerDay(new List<(DateTime, double)>()), Is.Null);
        Assert.That(LeakTrend.SlopePerDay(new List<(DateTime, double)> { (T0, 1) }), Is.Null);
        Assert.That(LeakTrend.SlopePerDay(Line(500, 0, 23)), Is.Null, "23 hours is under a day");
        Assert.That(LeakTrend.SlopePerDay(Line(500, 0, 24)), Is.Not.Null, "a full day is enough");
    }

    [Test]
    public void The_flag_fires_at_or_over_the_threshold_only()
    {
        var points = Line(200, 1000, 48);
        Assert.That(LeakTrend.IsLeaking(points, 200), Is.True);
        Assert.That(LeakTrend.IsLeaking(points, 150), Is.True);
        Assert.That(LeakTrend.IsLeaking(points, 250), Is.False);
        Assert.That(LeakTrend.IsLeaking(Line(-500, 9000, 48), 200), Is.False, "shrinking is not a leak");
    }

    [Test]
    public void The_flag_is_false_with_no_slope_or_a_threshold_that_is_off()
    {
        Assert.That(LeakTrend.IsLeaking(Line(9999, 0, 12), 200), Is.False, "too short a span");
        Assert.That(LeakTrend.IsLeaking(Line(9999, 0, 48), 0), Is.False, "0 turns the test off");
        Assert.That(LeakTrend.IsLeaking(Line(9999, 0, 48), -1), Is.False);
    }
}
