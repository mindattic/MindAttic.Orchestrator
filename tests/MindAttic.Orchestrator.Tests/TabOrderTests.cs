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
}
