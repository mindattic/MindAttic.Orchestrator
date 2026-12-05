using NUnit.Framework;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The "While you were away" toast's last-seen time shared (M.ORCH-T3119): looking at the dashboard on one node counts as
/// seen on every node, the newest time winning.</summary>
[TestFixture]
public class SharedLastSeenTests
{
    [Test]
    public void Last_seen_is_a_shared_banner_key()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MainViewModel.LastSeenKey, Is.EqualTo("banner/last-seen"));
            Assert.That(MeshUiKeys.IsShared(MainViewModel.LastSeenKey), Is.True);
            Assert.That(MainViewModel.IsNoticeKey(MainViewModel.LastSeenKey), Is.False);
        });
    }

    [Test]
    public void A_shared_row_reads_back_as_utc_and_a_bad_one_as_none()
    {
        var seen = new DateTime(2026, 12, 5, 10, 30, 0, DateTimeKind.Utc);
        Assert.Multiple(() =>
        {
            Assert.That(MainViewModel.SharedLastSeen(System.Text.Json.JsonSerializer.Serialize(seen)), Is.EqualTo(seen));
            Assert.That(MainViewModel.SharedLastSeen(System.Text.Json.JsonSerializer.Serialize(seen)).Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(MainViewModel.SharedLastSeen(null), Is.EqualTo(default(DateTime)));
            Assert.That(MainViewModel.SharedLastSeen("not json"), Is.EqualTo(default(DateTime)));
        });
    }

    [Test]
    public void The_newest_last_seen_wins()
    {
        var older = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        var newer = older.AddHours(1);
        Assert.Multiple(() =>
        {
            Assert.That(MainViewModel.Newest(older, newer), Is.EqualTo(newer));
            Assert.That(MainViewModel.Newest(newer, older), Is.EqualTo(newer));
            Assert.That(MainViewModel.Newest(default, older), Is.EqualTo(older));
        });
    }
}
