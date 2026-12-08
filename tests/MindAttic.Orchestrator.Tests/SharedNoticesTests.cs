using NUnit.Framework;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Status-bar notices' dismissals shared (M.ORCH-T2953): a notice dismissed on one node is dismissed on every node until
/// its message changes.</summary>
[TestFixture]
public class SharedNoticesTests
{
    [Test]
    public void A_notices_dismissal_is_a_shared_banner_key()
    {
        var key = MainViewModel.NoticeKey("mesh-down");
        Assert.Multiple(() =>
        {
            Assert.That(key, Is.EqualTo("banner/notice-mesh-down"));
            Assert.That(MeshUiKeys.IsShared(key), Is.True);
            Assert.That(MainViewModel.IsNoticeKey(key), Is.True);
            Assert.That(MainViewModel.IsNoticeKey("banner/other"), Is.False);
        });
    }

    [Test]
    public void A_dismissed_notice_is_hidden_until_its_message_changes()
    {
        var down = new StatusNotice(true, "Mesh down for 2 min", "", "mesh-down");
        var disk = new StatusNotice(true, "Disk full", "", "disk-hold");
        var plain = new StatusNotice(false, "No id", "");
        var dismissed = new Dictionary<string, string> { ["mesh-down"] = System.Text.Json.JsonSerializer.Serialize("Mesh down for 2 min") };
        Assert.Multiple(() =>
        {
            Assert.That(MainViewModel.Undismissed([down, disk, plain], id => dismissed.GetValueOrDefault(id)), Is.EqualTo(new[] { disk, plain }));
            Assert.That(MainViewModel.Undismissed([down with { Text = "Mesh down for 5 min" }], id => dismissed.GetValueOrDefault(id)), Has.Count.EqualTo(1));
            Assert.That(MainViewModel.Undismissed([down], _ => "not json"), Has.Count.EqualTo(1));
        });
    }
}
