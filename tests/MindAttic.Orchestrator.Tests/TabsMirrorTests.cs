using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The WPF tab strip mirrored into Core's TabsModel (M.ORCH-T3778): adds, closes, renames, recolours, status, reorders
/// and moves between logins all land, and only moved tabs change order keys.</summary>
[TestFixture]
public sealed class TabsMirrorTests
{
    private static TabEntry Tab(string id, string? title = null) => new(id, TabKind.Terminal, title ?? id, TabState.Idle, null, "");

    private static LoginTabs Login(string login, params TabEntry[] tabs) => new(login, tabs);

    private static string[] Ids(TabsModel model, string login) => [.. model.TabsFor(login).Select(t => t.Id)];

    [Test]
    public void Mirror_holds_each_logins_tabs_in_the_order_given()
    {
        var model = new TabsModel();
        Assert.That(model.Mirror([Login("a@x.com", Tab("t2"), Tab("t1")), Login("b@x.com", Tab("t3"))]), Is.True);
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t2", "t1" }));
        Assert.That(Ids(model, "b@x.com"), Is.EqualTo(new[] { "t3" }));
    }

    [Test]
    public void The_same_strip_again_changes_nothing_and_raises_nothing()
    {
        var model = new TabsModel();
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t2"))]);
        var raised = 0;
        model.Changed += () => raised++;
        Assert.That(model.Mirror([Login("A@X.com", Tab("t1"), Tab("t2"))]), Is.False);
        Assert.That(raised, Is.Zero);
    }

    [Test]
    public void A_closed_tab_drops_and_a_new_one_lands()
    {
        var model = new TabsModel();
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t2"))]);
        model.Mirror([Login("a@x.com", Tab("t2"), Tab("t3"))]);
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t2", "t3" }));
        Assert.That(model.Get("t1"), Is.Null);
    }

    [Test]
    public void Rename_recolour_and_status_follow_and_keep_the_tabs_place()
    {
        var model = new TabsModel();
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t2"))]);
        var order = model.Get("t1")!.Order;
        var raised = 0;
        model.Changed += () => raised++;
        model.Mirror([Login("a@x.com", Tab("t1", "renamed") with { Color = "#112233", Status = TabState.Asking }, Tab("t2"))]);
        var t1 = model.Get("t1")!;
        Assert.That((t1.Title, t1.Color, t1.Status, t1.Order), Is.EqualTo(("renamed", "#112233", TabState.Asking, order)));
        Assert.That(raised, Is.EqualTo(1));
    }

    [Test]
    public void Reordering_rekeys_only_the_moved_tab()
    {
        var model = new TabsModel();
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t2"), Tab("t3"))]);
        var before = model.TabsFor("a@x.com").ToDictionary(t => t.Id, t => t.Order);
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t3"), Tab("t2"))]);
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t1", "t3", "t2" }));
        Assert.That(model.Get("t1")!.Order, Is.EqualTo(before["t1"]));
        Assert.That(model.Get("t3")!.Order, Is.EqualTo(before["t3"]));
    }

    [Test]
    public void A_tab_moved_to_another_login_leaves_the_first()
    {
        var model = new TabsModel();
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t2")), Login("b@x.com", Tab("t3"))]);
        model.Mirror([Login("a@x.com", Tab("t2")), Login("b@x.com", Tab("t3"), Tab("t1"))]);
        Assert.That(model.LoginOf("t1"), Is.EqualTo("b@x.com"));
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t2" }));
        Assert.That(Ids(model, "b@x.com"), Is.EqualTo(new[] { "t3", "t1" }));
    }

    [Test]
    public void A_tab_listed_twice_counts_once()
    {
        var model = new TabsModel();
        model.Mirror([Login("a@x.com", Tab("t1"), Tab("t1", "again")), Login("b@x.com", Tab("t1"))]);
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t1" }));
        Assert.That(model.TabsFor("b@x.com"), Is.Empty);
        Assert.That(model.Slice().Logins.Select(l => l.Login), Is.EqualTo(new[] { "a@x.com" }));
    }

    [Test]
    public void Status_follows_the_rules_for_a_tab()
    {
        Assert.That(TabStatusRules.StateOf(TabActivity.Busy, asking: true), Is.EqualTo(TabState.Asking));
        Assert.That(TabStatusRules.StateOf(TabActivity.Busy, goal: true), Is.EqualTo(TabState.Goal));
        Assert.That(TabStatusRules.StateOf(TabActivity.Disabled, locked: true), Is.EqualTo(TabState.Locked));
    }
}
