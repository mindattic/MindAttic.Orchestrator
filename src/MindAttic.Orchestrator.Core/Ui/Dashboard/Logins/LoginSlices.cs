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

/// <summary>One login's card in the logins slice.</summary>
public sealed record LoginCard(string Email, string DisplayName, string? Color, bool SignedIn, bool Locked, bool Off,
    UsageWindow FiveHour, UsageWindow Weekly, string? Billing, string? Org);

/// <summary>One login's charts in the charts slice, with the cutoffs the login stops at (98% of 5 hours and 90% of the week by
/// default, each login's own when set): the 5-hour series (null for a solo Ultra login, which has none worth charting) and the weekly.</summary>
public sealed record LoginChart(string Email, ChartSeries? FiveHour, ChartSeries? Weekly, int FiveHourCutoffPercent, int WeeklyCutoffPercent);

/// <summary>The logins slice: every login's card (M.ORCH-T3772).</summary>
public sealed record LoginsSlice(IReadOnlyList<LoginCard> Logins);

/// <summary>The charts slice: every login's usage charts (M.ORCH-T3772).</summary>
public sealed record ChartsSlice(IReadOnlyList<LoginChart> Charts);
