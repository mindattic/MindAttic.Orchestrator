using NUnit.Framework;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The one mesh-wide rule new tabs are placed by (M.ORCH-T2802): login, then session start, ties by session key.</summary>
[TestFixture]
public class TabOrderTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static TabOrder.Place P(string? login, int minutes, string key) => new(login, T0.AddMinutes(minutes), key);

    [Test]
    public void Both_dashboards_list_the_same_CLIs_in_the_same_order_whatever_order_they_saw_them_in()
    {
        var a = new[] { P("b@x", 1, "PC2/1"), P("a@x", 5, "PC1/9"), P("a@x", 2, "PC2/3"), P(null, 0, "PC1/1") };
        var b = new[] { a[3], a[2], a[0], a[1] };
        Assert.That(TabOrder.Sorted(b), Is.EqualTo(TabOrder.Sorted(a)));
        Assert.That(TabOrder.Sorted(a), Is.EqualTo(new[] { a[2], a[1], a[0], a[3] }));
    }

    [Test]
    public void Ties_on_start_time_go_by_session_key_and_unknown_start_sorts_last()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TabOrder.Compare(P("a@x", 1, "PC1/2"), P("A@X", 1, "pc2/1")), Is.LessThan(0));
            Assert.That(TabOrder.Compare(new TabOrder.Place("a@x", default, "PC1/1"), P("a@x", 99, "PC9/9")), Is.GreaterThan(0));
        });
    }

    [Test]
    public void A_logins_CLIs_cluster_by_repo_family_each_family_by_start_time_and_no_repo_last()
    {
        TabOrder.Place R(int minutes, string? repo) => new("a@x", T0.AddMinutes(minutes), $"PC1/{minutes}", repo);
        var tabs = new[] { R(1, "REA.Core"), R(2, "Dissertation.Web"), R(3, null), R(4, "rea"), R(5, "Dissertation"), R(6, "Gadfly") };
        Assert.Multiple(() =>
        {
            Assert.That(TabOrder.Family("Dissertation.Web.Api"), Is.EqualTo("dissertation"));
            Assert.That(TabOrder.Family(" Gadfly "), Is.EqualTo("gadfly"));
            Assert.That(TabOrder.Family(null), Is.EqualTo(""));
            Assert.That(TabOrder.Sorted(tabs), Is.EqualTo(new[] { tabs[1], tabs[4], tabs[5], tabs[0], tabs[3], tabs[2] }));
        });
    }

    [Test]
    public void A_new_tab_goes_before_the_first_shown_tab_that_sorts_after_it_and_a_dragged_order_is_left_alone()
    {
        // Dragged: the later CLI first. Unknown places (null) are passed over.
        var shown = new TabOrder.Place?[] { null, P("a@x", 9, "PC1/9"), P("a@x", 1, "PC1/1") };
        Assert.Multiple(() =>
        {
            Assert.That(TabOrder.IndexFor(shown, P("a@x", 5, "PC2/5")), Is.EqualTo(1));
            Assert.That(TabOrder.IndexFor(shown, P("a@x", 10, "PC2/5")), Is.EqualTo(3));
            Assert.That(TabOrder.IndexFor([], P("a@x", 10, "PC2/5")), Is.EqualTo(0));
        });
    }

    [Test]
    public void A_tabs_shared_order_key_is_a_registered_tab_field_and_its_value_round_trips()
    {
        var key = TabOrder.SharedKey("SNOWCRASH/abc-1");
        Assert.Multiple(() =>
        {
            Assert.That(key, Is.EqualTo("tab/SNOWCRASH|abc-1/order"));
            Assert.That(Mesh.MeshUiKeys.IsShared(key), Is.True);
            Assert.That(TabOrder.IsSharedKey(key), Is.True);
            Assert.That(TabOrder.IsSharedKey("tab/SNOWCRASH|abc-1/name"), Is.False);
            Assert.That(TabOrder.OrderFrom(TabOrder.ValueOf("V")), Is.EqualTo("V"));
            Assert.That(TabOrder.OrderFrom("not json"), Is.Null);
            Assert.That(TabOrder.OrderFrom(TabOrder.ValueOf("A0")), Is.Null);
        });
    }

    [Test]
    public void Shared_order_lays_out_the_tabs_both_nodes_have_and_a_tab_only_one_has_keeps_its_slot()
    {
        var orders = new Dictionary<string, string> { ["A/1"] = "V", ["B/2"] = "F" };
        var shown = new[] { "A/1", "A/only", "B/2" };
        var arranged = TabOrder.Arrange(shown, k => k, k => orders.GetValueOrDefault(k));
        Assert.That(arranged, Is.EqualTo(new[] { "B/2", "A/only", "A/1" }));
    }

    [Test]
    public void A_drag_between_ordered_neighbours_writes_one_row_and_otherwise_orders_every_tab()
    {
        var orders = new Dictionary<string, string> { ["a"] = "F", ["b"] = "V", ["c"] = "k" };
        var one = TabOrder.Moved(["b", "c", "a"], "a", k => orders.GetValueOrDefault(k));
        Assert.Multiple(() =>
        {
            Assert.That(one, Has.Count.EqualTo(1));
            Assert.That(one[0].Key, Is.EqualTo("a"));
            Assert.That(string.CompareOrdinal(one[0].Order, "k"), Is.GreaterThan(0));
        });

        var all = TabOrder.Moved([null, "x", "y", "z"], "y", _ => null);
        Assert.Multiple(() =>
        {
            Assert.That(all.Select(w => w.Key), Is.EqualTo(new[] { "x", "y", "z" }));
            Assert.That(all.Select(w => w.Order), Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
        });
    }
}
