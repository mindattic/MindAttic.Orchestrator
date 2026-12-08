using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The shared sidebar width (M.ORCH-T4064): none until set, a set width published and clamped, the same width again no
/// change, and a width out of range refused by the command's check.</summary>
public sealed class LayoutModelTests
{
    [Test]
    public void A_set_width_is_published_and_clamped()
    {
        var layout = new LayoutModel(null);
        Assert.That(layout.Source.Value.SidebarWidth, Is.Null);
        Assert.That(layout.SetSidebarWidth(320), Is.True);
        Assert.That(layout.Source.Value.SidebarWidth, Is.EqualTo(320));
        Assert.That(layout.SetSidebarWidth(320), Is.False);
        layout.SetSidebarWidth(5000);
        Assert.That(layout.SidebarWidth, Is.EqualTo(LayoutModel.MaxWidth));
    }

    [Test]
    public void Compact_layout_is_off_until_turned_on_and_keeps_the_width()
    {
        var layout = new LayoutModel(null);
        layout.SetSidebarWidth(320);
        Assert.That(layout.Source.Value.Compact, Is.False);
        Assert.That(layout.SetCompact(true), Is.True);
        Assert.That(layout.Source.Value.Compact, Is.True);
        Assert.That(layout.Source.Value.SidebarWidth, Is.EqualTo(320));
        Assert.That(layout.SetCompact(true), Is.False);
        Assert.That(layout.SetCompact(false), Is.True);
        Assert.That(layout.Source.Value.Compact, Is.False);
    }

    [Test]
    public void The_command_refuses_a_width_out_of_range()
    {
        Assert.That(LayoutModel.Problems(new SetSidebarWidthCommand(40)), Is.Not.Empty);
        Assert.That(LayoutModel.Problems(new SetSidebarWidthCommand(280)), Is.Empty);
    }
}
