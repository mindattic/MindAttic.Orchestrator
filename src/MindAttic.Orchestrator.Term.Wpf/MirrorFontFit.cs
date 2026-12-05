namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// How a viewer that doesn't own its session's size shows the session's whole grid in its pane (M.ORCH-T2801): instead of
/// letterboxing (a grid smaller than the pane) or cropping (a bigger one), the font is scaled so the grid just fits, kept between
/// the Vault settings MirrorFontMinPt and MirrorFontMaxPt. Pure, so it is tested without a renderer.
/// </summary>
public static class MirrorFontFit
{
    /// <summary>
    /// The largest whole font size, in points, at which <paramref name="cols"/> by <paramref name="rows"/> cells fit in a pane of
    /// <paramref name="paneWidth"/> by <paramref name="paneHeight"/>, given one cell measured <paramref name="cellWidth"/> by
    /// <paramref name="cellHeight"/> (the same units as the pane) at <paramref name="cellPoints"/>: a cell grows in proportion to
    /// the font. Kept between <paramref name="minPoints"/> and <paramref name="maxPoints"/> (either order; at least 1). With
    /// nothing to go on (an unmeasured pane or cell, no grid) it is <paramref name="cellPoints"/> within those bounds.
    /// </summary>
    public static short Fit(double paneWidth, double paneHeight, double cellWidth, double cellHeight, double cellPoints,
        int cols, int rows, short minPoints, short maxPoints)
    {
        var lo = Math.Max((short)1, Math.Min(minPoints, maxPoints));
        var hi = Math.Max(lo, Math.Max(minPoints, maxPoints));
        if (!Positive(cellPoints)) return lo;
        if (!Positive(paneWidth) || !Positive(paneHeight) || !Positive(cellWidth) || !Positive(cellHeight) || cols <= 0 || rows <= 0)
            return Clamp(Math.Round(cellPoints), lo, hi);
        var byWidth = paneWidth * cellPoints / (cols * cellWidth);
        var byHeight = paneHeight * cellPoints / (rows * cellHeight);
        // A hair of slack, so a grid that fits exactly isn't pushed down a point by rounding.
        return Clamp(Math.Floor(Math.Min(byWidth, byHeight) + 1e-6), lo, hi);
    }

    private static bool Positive(double value) => value > 0 && double.IsFinite(value);

    private static short Clamp(double points, short lo, short hi) => (short)Math.Clamp(points, lo, hi);
}
