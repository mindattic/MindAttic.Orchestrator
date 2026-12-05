using MindAttic.Orchestrator.Term.Wpf;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A viewer that doesn't own the session's size fits the session's grid to its pane by the font (M.ORCH-T2801).</summary>
public sealed class MirrorFontFitTests
{
    // A cell 9 by 20 at 12 points: 0.75 by 1.6667 a point.
    private const double CellW = 9, CellH = 20, CellPt = 12;

    [Test]
    public void The_grid_fits_by_its_tighter_side()
    {
        // 120x30 at 12pt is 1080x600: a 1080x600 pane fits 12 exactly, a 540x600 one only 6 (width-bound).
        Assert.That(MirrorFontFit.Fit(1080, 600, CellW, CellH, CellPt, 120, 30, 3, 72), Is.EqualTo(12));
        Assert.That(MirrorFontFit.Fit(540, 600, CellW, CellH, CellPt, 120, 30, 3, 72), Is.EqualTo(6));
        Assert.That(MirrorFontFit.Fit(1080, 300, CellW, CellH, CellPt, 120, 30, 3, 72), Is.EqualTo(6), "height-bound");
    }

    [Test]
    public void It_never_overflows_rounding_down()
    {
        // 1079 is just short of 12 points' 1080: 11, never 12.
        Assert.That(MirrorFontFit.Fit(1079, 600, CellW, CellH, CellPt, 120, 30, 3, 72), Is.EqualTo(11));
    }

    [Test]
    public void It_grows_for_a_bigger_pane_and_shrinks_for_a_smaller_one()
    {
        Assert.That(MirrorFontFit.Fit(1620, 900, CellW, CellH, CellPt, 120, 30, 3, 72), Is.EqualTo(18));
        Assert.That(MirrorFontFit.Fit(720, 400, CellW, CellH, CellPt, 120, 30, 3, 72), Is.EqualTo(8));
    }

    [Test]
    public void It_is_kept_within_the_bounds_either_way_round()
    {
        Assert.That(MirrorFontFit.Fit(5000, 5000, CellW, CellH, CellPt, 80, 24, 6, 14), Is.EqualTo(14));
        Assert.That(MirrorFontFit.Fit(100, 100, CellW, CellH, CellPt, 200, 60, 6, 14), Is.EqualTo(6));
        Assert.That(MirrorFontFit.Fit(100, 100, CellW, CellH, CellPt, 200, 60, 14, 6), Is.EqualTo(6), "swapped bounds");
        Assert.That(MirrorFontFit.Fit(1, 1, CellW, CellH, CellPt, 200, 60, 0, 0), Is.EqualTo(1), "never below 1");
    }

    [Test]
    public void With_nothing_measured_it_keeps_the_current_size_within_the_bounds()
    {
        Assert.That(MirrorFontFit.Fit(0, 600, CellW, CellH, CellPt, 120, 30, 6, 14), Is.EqualTo(12));
        Assert.That(MirrorFontFit.Fit(1080, 600, 0, CellH, CellPt, 120, 30, 6, 14), Is.EqualTo(12));
        Assert.That(MirrorFontFit.Fit(1080, 600, CellW, CellH, CellPt, 0, 30, 6, 14), Is.EqualTo(12));
        Assert.That(MirrorFontFit.Fit(double.NaN, 600, CellW, CellH, 20, 120, 30, 6, 14), Is.EqualTo(14));
    }
}
