namespace MindAttic.Orchestrator.Ui.Dashboard.Logins;

/// <summary>
/// The usage chart under a CLI's terminal (M.ORCH-T1887): a fixed share of the terminal frame's height, so it grows and shrinks
/// with the window, floored so a short window still draws a readable line and capped so a tall one doesn't spend the terminal's
/// rows on it. The floor gives way in a very short frame (the phone layout, M.ORCH-T1543): the chart never takes more than
/// <see cref="MaxShare"/> of the frame, so the terminal always keeps most of it.
/// </summary>
public static class TerminalChartSize
{
    /// <summary>The chart's share of the terminal frame's height.</summary>
    public const double Share = 0.12;

    /// <summary>The floor, in pixels: never shorter than this unless that's over <see cref="MaxShare"/> of the frame.</summary>
    public const double MinHeight = 48;

    /// <summary>Never more than this share of the frame, even when that's under <see cref="MinHeight"/>.</summary>
    public const double MaxShare = 0.25;

    /// <summary>The cap, in pixels: never taller than this however tall the frame.</summary>
    public const double MaxHeight = 220;

    /// <summary>The chart's height for a frame <paramref name="frameHeight"/> tall; 0 before layout.</summary>
    public static double HeightFor(double frameHeight) =>
        double.IsFinite(frameHeight) && frameHeight > 0
            ? Math.Clamp(frameHeight * Share, Math.Min(MinHeight, frameHeight * MaxShare), MaxHeight)
            : 0;
}
