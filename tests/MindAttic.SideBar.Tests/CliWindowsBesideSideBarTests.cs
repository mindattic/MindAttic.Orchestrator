using NUnit.Framework;
using CoreCliWindows = MindAttic.SideBar.Ui.Dashboard.CliWindows;

namespace MindAttic.SideBar.Tests;

/// <summary>Where a clicked CLI's window goes when the pinned sidebar covers part of it (M.ORCH-T5111).</summary>
[TestFixture]
public sealed class CliWindowsBesideSideBarTests
{
    private static readonly (int, int, int, int) Work = (360, 0, 2560, 1392), Pinned = (0, 0, 360, 1392);

    [Test]
    public void A_window_under_the_pinned_sidebar_moves_beside_it_at_its_own_size() =>
        Assert.That(CoreCliWindows.OutFromUnder((100, 50, 1100, 750), Work, Pinned), Is.EqualTo((360, 50, 1360, 750)));

    [Test]
    public void A_window_wider_than_the_space_left_is_made_to_fit() =>
        Assert.That(CoreCliWindows.OutFromUnder((0, 0, 2560, 1440), Work, Pinned), Is.EqualTo((360, 0, 2560, 1392)));

    [Test]
    public void A_window_clear_of_the_sidebar_keeps_its_place() =>
        Assert.That(CoreCliWindows.OutFromUnder((360, 0, 1360, 700), Work, Pinned), Is.Null);

    [Test]
    public void An_unpinned_sidebar_moves_nothing() =>
        Assert.That(CoreCliWindows.OutFromUnder((100, 50, 1100, 750), (0, 0, 2560, 1392), Pinned), Is.Null);

    [Test]
    public void Beside_a_right_docked_sidebar_the_window_moves_left() =>
        Assert.That(CoreCliWindows.OutFromUnder((1500, 0, 2500, 700), (0, 0, 2200, 1392), (2200, 0, 2560, 1392)), Is.EqualTo((1200, 0, 2200, 700)));
}
