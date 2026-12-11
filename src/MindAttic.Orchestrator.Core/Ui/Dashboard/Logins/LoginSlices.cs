using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Ui.Dashboard.Logins;

/// <summary>A chart colour by meaning, which each UI maps to its own theme (WPF: MaAccent, MaGood, MaWarn, MaBad).</summary>
public enum ChartTone
{
    /// <summary>The target line.</summary>
    Accent,
    /// <summary>Below pace, or landing under target.</summary>
    Good,
    /// <summary>Landing over the target but under 100%.</summary>
    Warn,
    /// <summary>Above pace, or landing past 100%.</summary>
    Bad,
}

/// <summary>How a <see cref="ChartReferenceLine"/> is stroked.</summary>
public enum ChartDash
{
    /// <summary>A continuous line.</summary>
    Solid,
    /// <summary>Dashes (a pace line).</summary>
    Dashed,
    /// <summary>Dots.</summary>
    Dotted,
}

/// <summary>One reading: a percent at an instant; <paramref name="Tone"/> colours the stretch that ends here (null: the accent).</summary>
public sealed record ChartPoint(DateTime AtUtc, double Percent, ChartTone? Tone = null);

/// <summary>A line behind the data: a level (the target) or a path (the pace); a null <paramref name="Tone"/> is muted.</summary>
public sealed record ChartReferenceLine(IReadOnlyList<ChartPoint> Path, ChartTone? Tone = null, ChartDash Dash = ChartDash.Solid,
    double Thickness = 1, string? Label = null);

/// <summary>Where the line is headed by the reset: a dotted segment from the last point, labelled at its end.</summary>
public sealed record ChartProjection(DateTime AtUtc, double Percent, ChartTone? Tone = null, string? Label = null);

/// <summary>One window's chart (5-hour or weekly): the axis, the line so far, its end label, the projection and the reference lines.</summary>
public sealed record ChartSeries(DateTime StartUtc, DateTime EndUtc, IReadOnlyList<ChartPoint> Points, string? EndLabel = null,
    ChartProjection? Projection = null, IReadOnlyList<ChartReferenceLine>? ReferenceLines = null);

/// <summary>The usage bars' fixed band on the raw percentage (M.ORCH-T1191): under a third, the middle third, two-thirds up.</summary>
public enum UsageBand
{
    /// <summary>Under 34% (green).</summary>
    Low,
    /// <summary>34% to under 67% (the theme's text colour).</summary>
    Mid,
    /// <summary>67% and up (orange).</summary>
    High,
}

/// <summary>One usage window on a login card: the percent used (null before any reading) and when it resets (null when unknown).</summary>
public sealed record UsageWindow(double? Used, DateTime? ResetAt)
{
    /// <summary>The bar's fill: the used percent, never below 0; 0 before any reading.</summary>
    public double Bar => LoginCardsModel.BarPercent(Used);

    /// <summary>The bar's colour band.</summary>
    public UsageBand Band => LoginCardsModel.BandOf(Used);
}

/// <summary>The window that governs a login's pace (M.ORCH-T4796): none when nothing is paced.</summary>
public enum PaceLimit
{
    FiveHour,
    Weekly,
    Both,
    None,
}

/// <summary>A login's week against its pace as <see cref="AccountPacer"/> worked it out, shown only (M.ORCH-T4796): where the
/// week's pace line is now and the cutoff it ends at (null with no week running), the window governing the pace, what the week's
/// pace holds back now (null when nothing), whether the login's plan has no 5-hour window (<see cref="NoFiveHourWindow"/>, Ultra) and
/// whether a login whose plan has one lacks a current reading of it (<see cref="NoFiveHourReading"/>, M.ORCH-T4803).</summary>
public sealed record WeeklyPaceLine(double? LinePercent, double? CutoffPercent, PaceLimit Limit, string? Hold, bool NoFiveHourWindow, bool NoFiveHourReading)
{
    public static WeeklyPaceLine None { get; } = new(null, null, PaceLimit.None, null, false, false);

    /// <summary>From the pacer's own results: <paramref name="pace"/>, the week it paced (<see cref="AccountPace.WeeklyUtilization"/>),
    /// <see cref="AccountPace.NoFiveHourWindow"/> (<paramref name="noFiveHourWindow"/>: no window or no reading, what the pacer acts
    /// on) and <see cref="AccountPace.PlanHasNoFiveHourWindow"/>. Nothing is worked out again.</summary>
    public static WeeklyPaceLine Of(Pace? pace, Utilization? week, bool noFiveHourWindow, bool planHasNoFiveHourWindow)
    {
        var running = week is { Ended: false, Unknown: false } w && w.EndUtc > w.NowUtc;
        var weekPaced = pace?.WeeklyPaceLinePercent is not null || pace?.WeeklyWindDownPercent is not null;
        var limit = pace is null || (!pace.IsPaced && !weekPaced) ? PaceLimit.None
            : noFiveHourWindow || pace.Governing == "weekly" ? PaceLimit.Weekly
            : weekPaced ? PaceLimit.Both
            : PaceLimit.FiveHour;
        var hold = pace?.WeeklyWindDownPercent is not null
            ? $"Nothing new starts within its headroom under the {pace.TargetPercent:0}% weekly cutoff; the running work finishes."
            : pace?.WeeklyPaceLinePercent is not null
                ? $"New subagents start slower ({pace.SubagentAllowance} at once)" +
                  (pace.AgentDelaySeconds > 0 ? $" and tool calls wait about {pace.AgentDelaySeconds:0.#}s each" : "") + "."
                : null;
        return new(running ? week!.PaceAt(week.NowUtc) : null, running ? week!.TargetPercent : null, limit, hold, planHasNoFiveHourWindow, noFiveHourWindow && !planHasNoFiveHourWindow);
    }

    /// <summary>"pace line 34%, ending at 90% at the reset", or "no week running" with no line (the renderer's paceLineText).</summary>
    public string LineText => LinePercent is not { } line ? "no week running"
        : $"pace line {Whole(line)}%" + (CutoffPercent is { } end ? $", ending at {Whole(end)}% at the reset" : "");

    /// <summary>Which window governs, in words (the renderer's paceLimitText).</summary>
    public string LimitText => Limit switch
    {
        PaceLimit.FiveHour => "the 5-hour window governs",
        PaceLimit.Weekly => "the week governs",
        PaceLimit.Both => "both windows govern",
        _ => "nothing paced",
    };

    /// <summary>The week's pace in one line, as the CLI prints it: its line and where it ends, which limit governs and the hold it
    /// causes, as given (the renderer's weeklyPaceText).</summary>
    public string Text => string.Join(" · ", new[] { LineText, LimitText, Hold }.Where(s => !string.IsNullOrEmpty(s)));

    private static string Whole(double p) => Math.Round(p, MidpointRounding.AwayFromZero).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>One login's card in the logins slice, with its week's pace (<see cref="WeeklyPace"/>, M.ORCH-T4796).</summary>
public sealed record LoginCard(string Email, string DisplayName, string? Color, bool SignedIn, bool Locked, bool Off,
    UsageWindow FiveHour, UsageWindow Weekly, string? Billing, string? Org)
{
    public WeeklyPaceLine WeeklyPace { get; init; } = WeeklyPaceLine.None;
}

/// <summary>One login's charts in the charts slice, with the cutoffs the login stops at (98% of 5 hours and 90% of the week by
/// default, each login's own when set): the 5-hour series (null for a solo Ultra login, which has none worth charting) and the weekly.</summary>
public sealed record LoginChart(string Email, ChartSeries? FiveHour, ChartSeries? Weekly, int FiveHourCutoffPercent, int WeeklyCutoffPercent);

/// <summary>The logins slice: every login's card (M.ORCH-T3772).</summary>
public sealed record LoginsSlice(IReadOnlyList<LoginCard> Logins);

/// <summary>The charts slice: every login's usage charts (M.ORCH-T3772).</summary>
public sealed record ChartsSlice(IReadOnlyList<LoginChart> Charts);
