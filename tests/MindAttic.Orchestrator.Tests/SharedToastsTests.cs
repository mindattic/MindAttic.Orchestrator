using NUnit.Framework;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Toasts shared across the mesh (M.ORCH-T3118): each toast is a banner/toast-{id} row, and every node builds the
/// Notifications badge and list from the same rows by the same rule.</summary>
[TestFixture]
public class SharedToastsTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Default = TimeSpan.FromMinutes(2);

    private static KeyValuePair<string, MeshUiState.Row> Stored(string id, ToastRow? row, bool deleted = false, string? key = null)
    {
        var k = key ?? SharedToasts.Key(id);
        return new(k, new MeshUiState.Row("owner", k, row is null ? null : SharedToasts.ValueOf(row), deleted, 1, Guid.NewGuid(), "node", null, Now));
    }

    private static ToastRow At(int secondsAgo, double? lifetime = null) =>
        new("Repo needs you", "Waiting.", "waiting", Now.AddSeconds(-secondsAgo), lifetime);

    [Test]
    public void A_toasts_row_is_a_shared_banner_key()
    {
        var key = SharedToasts.Key("abc123");
        Assert.Multiple(() =>
        {
            Assert.That(key, Is.EqualTo("banner/toast-abc123"));
            Assert.That(MeshUiKeys.IsShared(key), Is.True);
            Assert.That(SharedToasts.IsKey(key), Is.True);
            Assert.That(SharedToasts.IdOf(key), Is.EqualTo("abc123"));
            Assert.That(SharedToasts.IsKey("banner/notice-mesh-down"), Is.False);
            Assert.That(SharedToasts.IdOf("banner/last-seen"), Is.Null);
        });
    }

    [Test]
    public void A_row_round_trips_with_its_named_fields()
    {
        var row = new ToastRow("Looks stuck", "A session repeats.", "over", Now, 900, "Repo.A", "M.ORCH-T1", "Jordan");
        var json = SharedToasts.ValueOf(row);
        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Contain("\"title\":").And.Contain("\"text\":").And.Contain("\"kind\":\"over\"").And.Contain("\"at\":")
                .And.Contain("\"lifetime\":900").And.Contain("\"repo\":\"Repo.A\"").And.Contain("\"ticket\":").And.Contain("\"tab\":\"Jordan\""));
            Assert.That(SharedToasts.Parse(json), Is.EqualTo(row));
            Assert.That(SharedToasts.ValueOf(At(0)), Does.Not.Contain("lifetime").And.Not.Contain("repo"));
            Assert.That(SharedToasts.Parse("not json"), Is.Null);
            Assert.That(SharedToasts.Parse(null), Is.Null);
            Assert.That(SharedToasts.Parse("{\"title\":\"t\"}"), Is.Null);
        });
    }

    [Test]
    public void Live_keeps_alive_rows_newest_first_and_expires_the_rest()
    {
        var rows = new[]
        {
            Stored("old", At(60)),
            Stored("new", At(5)),
            Stored("expired", At(200)),
            Stored("long", At(600, lifetime: 900)),
            Stored("gone", At(1), deleted: true),
            Stored("bad", null),
            Stored("x", At(1), key: "banner/notice-x"),
        };
        var live = SharedToasts.Live(rows, Now, Default, 4, out var expired);
        Assert.Multiple(() =>
        {
            Assert.That(live.Select(t => t.Id), Is.EqualTo(new[] { "new", "old", "long" }));
            Assert.That(expired, Is.EqualTo(new[] { "expired" }));
        });
    }

    [Test]
    public void Live_caps_at_max_and_expires_the_oldest_the_same_on_every_node()
    {
        var rows = new[] { Stored("a", At(10)), Stored("b", At(20)), Stored("c", At(30)), Stored("d", At(10)) };
        var one = SharedToasts.Live(rows, Now, Default, 2, out var expiredOne);
        var other = SharedToasts.Live(rows.AsEnumerable().Reverse(), Now, Default, 2, out var expiredOther);
        Assert.Multiple(() =>
        {
            Assert.That(one.Select(t => t.Id), Is.EqualTo(new[] { "a", "d" }));
            Assert.That(other.Select(t => t.Id), Is.EqualTo(one.Select(t => t.Id)));
            Assert.That(expiredOne, Is.EquivalentTo(new[] { "b", "c" }));
            Assert.That(expiredOther, Is.EquivalentTo(expiredOne));
        });
    }

    [Test]
    public void A_toast_and_its_row_carry_the_same_content()
    {
        var toast = new ToastViewModel("Moved a CLI", "Repo.A moved.", Palette.Working, null) { Lifetime = TimeSpan.FromMinutes(15), Tab = "Jordan" };
        var row = SharedToasts.RowOf(toast);
        var back = SharedToasts.ToastOf(toast.Id, row, null);
        Assert.Multiple(() =>
        {
            Assert.That(row.Title, Is.EqualTo("Moved a CLI"));
            Assert.That(row.Kind, Is.EqualTo("working"));
            Assert.That(row.LifetimeSeconds, Is.EqualTo(900));
            Assert.That(back.Id, Is.EqualTo(toast.Id));
            Assert.That(back.IsShared, Is.True);
            Assert.That(back.Title, Is.EqualTo(toast.Title));
            Assert.That(back.Body, Is.EqualTo(toast.Body));
            Assert.That(back.CreatedUtc, Is.EqualTo(toast.CreatedUtc));
            Assert.That(back.Lifetime, Is.EqualTo(toast.Lifetime));
            Assert.That(SharedToasts.KindOf(back.Accent), Is.EqualTo("working"));
            Assert.That(SharedToasts.KindOf(Palette.Over), Is.EqualTo("over"));
            Assert.That(SharedToasts.KindOf(SharedToasts.BrushOf("nonsense")), Is.EqualTo("waiting"));
        });
    }
}
