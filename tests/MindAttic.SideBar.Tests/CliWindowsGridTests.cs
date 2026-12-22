using NUnit.Framework;
using CoreCliWindows = MindAttic.SideBar.Ui.Dashboard.CliWindows;

namespace MindAttic.SideBar.Tests;

/// <summary>The sidebar's Arrange (M.ORCH-T5115, M.ORCH-T5118): the grid a cmd.cli.tile call asks for, the grid picked when it
/// asks for none, and each window's cell, worked out from the screen's work area so the cells fill it exactly.</summary>
[TestFixture]
public sealed class CliWindowsGridTests
{
    [TestCase(2, 1)]
    [TestCase(3, 1)]
    [TestCase(3, 2)]
    [TestCase(6, 1)]
    [TestCase(6, 3)]
    public void Every_arrangement_fills_a_5120_by_1392_work_area_exactly_with_cells_a_pixel_apart_at_most(int cols, int rows)
    {
        var cells = Enumerable.Range(0, cols * rows).Select(i => CoreCliWindows.GridCell(0, 0, 5120, 1392, cols, rows, i)).ToList();

        Assert.That(cells.Sum(c => (long)(c.Right - c.Left) * (c.Bottom - c.Top)), Is.EqualTo(5120L * 1392));
        Assert.That(cells.Max(c => c.Right - c.Left) - cells.Min(c => c.Right - c.Left), Is.LessThanOrEqualTo(1));
        Assert.That(cells.Max(c => c.Bottom - c.Top) - cells.Min(c => c.Bottom - c.Top), Is.LessThanOrEqualTo(1));
        Assert.That(cells[0], Is.EqualTo((0, 0, cells[0].Right, cells[0].Bottom)));
        Assert.That((cells[^1].Right, cells[^1].Bottom), Is.EqualTo((5120, 1392)));
    }

    [Test]
    public void Three_by_two_goes_left_to_right_then_top_to_bottom()
    {
        Assert.That(CoreCliWindows.GridCell(0, 0, 5120, 1392, 3, 2, 0), Is.EqualTo((0, 0, 1706, 696)));
        Assert.That(CoreCliWindows.GridCell(0, 0, 5120, 1392, 3, 2, 2), Is.EqualTo((3413, 0, 5120, 696)));
        Assert.That(CoreCliWindows.GridCell(0, 0, 5120, 1392, 3, 2, 3), Is.EqualTo((0, 696, 1706, 1392)));
    }

    [TestCase(5120, 1392, 10, 6)]
    [TestCase(5120 - 360, 1392, 10, 6)]
    [TestCase(1920 - 360, 1032, 3, 5)]
    [TestCase(300, 100, 1, 1)]
    public void No_more_columns_or_rows_than_leave_every_window_its_smallest_size(int width, int height, int cols, int rows) =>
        Assert.That(CoreCliWindows.RoomIn(width, height, 466, 200), Is.EqualTo((cols, rows)));

    [TestCase(6, 6, 1, 3, 5, 3, 2)]
    [TestCase(5, 5, 1, 10, 6, 5, 1)]
    [TestCase(5, 1, 6, 4, 2, 3, 2)]
    [TestCase(10, 3, 2, 10, 6, 3, 2)]
    [TestCase(40, 12, 6, 3, 5, 3, 5)]
    public void A_grid_too_wide_or_tall_for_the_screen_turns_into_one_that_fits_and_still_holds_the_windows(
        int n, int cols, int rows, int roomCols, int roomRows, int gotCols, int gotRows) =>
        Assert.That(CoreCliWindows.WithinRoom(n, (cols, rows), (roomCols, roomRows)), Is.EqualTo((gotCols, gotRows)));

    [Test]
    public void Five_in_a_3x2_keep_even_cells_and_leave_the_lower_right_open()
    {
        var cells = Enumerable.Range(0, 5).Select(i => CoreCliWindows.GridCell(0, 0, 3000, 1000, 3, 2, i)).ToList();

        Assert.That(cells[^1], Is.EqualTo((1000, 500, 2000, 1000)));
        Assert.That(cells.Select(c => c.Right - c.Left), Is.All.EqualTo(1000));
    }

    [Test]
    public void A_work_area_off_the_origin_keeps_its_offset()
    {
        // A second screen to the right, below a top taskbar.
        Assert.That(CoreCliWindows.GridCell(2560, 40, 4480, 1080, 2, 1, 1), Is.EqualTo((3520, 40, 4480, 1080)));
    }

    [Test]
    public void Neighbouring_cells_share_their_edge_so_no_gap_or_overlap_opens()
    {
        for (var i = 0; i < 5; i++)
            Assert.That(CoreCliWindows.GridCell(0, 0, 5120, 1392, 6, 1, i).Right, Is.EqualTo(CoreCliWindows.GridCell(0, 0, 5120, 1392, 6, 1, i + 1).Left));
    }

    [TestCase(1, 1, 1)]
    [TestCase(3, 3, 1)]
    [TestCase(4, 2, 2)]
    [TestCase(8, 4, 2)]
    [TestCase(9, 3, 3)]
    [TestCase(18, 6, 3)]
    public void With_no_grid_asked_for_one_row_holds_up_to_three_two_up_to_eight_and_three_beyond(int n, int cols, int rows) =>
        Assert.That(CoreCliWindows.AutoGrid(n), Is.EqualTo((cols, rows)));

    [Test]
    public void The_call_may_ask_for_1_to_12_columns_and_1_to_6_rows_and_anything_else_is_left_to_the_auto_grid()
    {
        Assert.That(CoreCliWindows.GridAsked(3, 2), Is.EqualTo(((int?)3, (int?)2)));
        Assert.That(CoreCliWindows.GridAsked(12, 6), Is.EqualTo(((int?)12, (int?)6)));
        Assert.That(CoreCliWindows.GridAsked(13, 7), Is.EqualTo(((int?)null, (int?)null)));
        Assert.That(CoreCliWindows.GridAsked(0, -1), Is.EqualTo(((int?)null, (int?)null)));
        Assert.That(CoreCliWindows.GridAsked(null, 2), Is.EqualTo(((int?)null, (int?)2)));
        Assert.That(CoreCliWindows.GridAsked(3.9, 1.2), Is.EqualTo(((int?)3, (int?)1)));
    }

    [Test]
    public void Unpinned_a_6x1_starts_at_the_screens_left_edge_even_with_the_sidebar_slid_in()
    {
        var work = (Left: 0, Top: 0, Right: 5120, Bottom: 1392);
        var (area, fromRight) = CoreCliWindows.BesideTheSideBar(work, (0, 0, 320, 1392));

        Assert.That(fromRight, Is.False);
        Assert.That(area, Is.EqualTo(work));
        var cells = Enumerable.Range(0, 6).Select(i => CoreCliWindows.GridCell(area.Left, area.Top, area.Right, area.Bottom, 6, 1, i)).ToList();
        Assert.That(cells[0].Left, Is.EqualTo(0));
        Assert.That(cells[^1].Right, Is.EqualTo(5120));
    }

    [Test]
    public void Pinned_the_arrangement_starts_at_the_work_area_which_is_the_sidebars_right_edge()
    {
        var work = (Left: 320, Top: 0, Right: 5120, Bottom: 1392);

        Assert.That(CoreCliWindows.BesideTheSideBar(work, (0, 0, 320, 1392)), Is.EqualTo((work, false)));
        Assert.That(CoreCliWindows.BesideTheSideBar(work, null), Is.EqualTo((work, false)));
    }

    [Test]
    public void Docked_right_a_3x1_runs_right_to_left_from_the_sidebars_left_edge_in_equal_columns()
    {
        // M.ORCH-T5301: slid in at the right edge, the sidebar's left edge is the arrangement's last pixel, the first cell next to it.
        var work = (Left: 0, Top: 0, Right: 3600, Bottom: 1392);
        var (area, fromRight) = CoreCliWindows.BesideTheSideBar(work, (3240, 0, 3600, 1392));

        Assert.That(area, Is.EqualTo((0, 0, 3240, 1392)));
        Assert.That(fromRight, Is.True);
        var cells = Enumerable.Range(0, 3)
            .Select(i => CoreCliWindows.Mirrored(area, CoreCliWindows.GridCell(area.Left, area.Top, area.Right, area.Bottom, 3, 1, i))).ToList();
        Assert.That(cells[0], Is.EqualTo((2160, 0, 3240, 1392)));
        Assert.That(cells[2], Is.EqualTo((0, 0, 1080, 1392)));
    }

    [Test]
    public void Pinned_right_the_area_is_kept_and_the_order_starts_at_the_right()
    {
        var work = (Left: 0, Top: 0, Right: 3240, Bottom: 1392);

        Assert.That(CoreCliWindows.BesideTheSideBar(work, (3240, 0, 3600, 1392)), Is.EqualTo((work, true)));
        Assert.That(CoreCliWindows.BesideTheSideBar((360, 0, 3600, 1392), (0, 0, 360, 1392)), Is.EqualTo(((360, 0, 3600, 1392), false)), "pinned left");
    }
}
