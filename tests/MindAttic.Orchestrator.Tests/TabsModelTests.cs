using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Tabs, their order, status and moves live in Core's TabsModel (M.ORCH-T3680), with no WPF.</summary>
[TestFixture]
public sealed class TabsModelTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);

    private static TabEntry Tab(string id, string order = "") => new(id, TabKind.Terminal, id, TabState.Idle, null, order, "node1", "claude", "Repo");

    private static string[] Ids(TabsModel model, string login) => [.. model.TabsFor(login).Select(t => t.Id)];

    [Test]
    public void New_tabs_go_last_in_the_order_they_were_put()
    {
        var model = new TabsModel();
        model.Put("a@x.com", Tab("t1"));
        model.Put("a@x.com", Tab("t2"));
        model.Put("A@X.com", Tab("t3"));
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t1", "t2", "t3" }));
        Assert.That(model.TabsFor("a@x.com").All(t => FractionalIndex.IsValid(t.Order)));
    }

    [Test]
    public void Putting_a_tab_again_keeps_its_place()
    {
        var model = new TabsModel();
        model.Put("a@x.com", Tab("t1"));
        model.Put("a@x.com", Tab("t2"));
        model.Put("a@x.com", Tab("t1") with { Title = "renamed" });
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t1", "t2" }));
        Assert.That(model.Get("t1")?.Title, Is.EqualTo("renamed"));
    }

    [Test]
    public void Equal_order_keys_sort_by_tab_id()
    {
        var model = new TabsModel();
        model.Put("a@x.com", Tab("b", "V"));
        model.Put("a@x.com", Tab("a", "V"));
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public void Reordering_within_a_login_changes_only_the_moved_tab()
    {
        var model = new TabsModel();
        foreach (var id in new[] { "t1", "t2", "t3" }) model.Put("a@x.com", Tab(id));
        var before = model.TabsFor("a@x.com").ToDictionary(t => t.Id, t => t.Order);

        Assert.That(model.Move("t3", "a@x.com", beforeTabId: "t1"), Is.True);

        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t3", "t1", "t2" }));
        Assert.That(model.Get("t1")?.Order, Is.EqualTo(before["t1"]));
        Assert.That(model.Get("t2")?.Order, Is.EqualTo(before["t2"]));

        Assert.That(model.Move("t3", "a@x.com", afterTabId: "t1"), Is.True);
        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t1", "t3", "t2" }));
    }

    [Test]
    public void Moving_to_another_login_takes_the_tab_there()
    {
        var model = new TabsModel();
        model.Put("a@x.com", Tab("t1"));
        model.Put("a@x.com", Tab("t2"));
        model.Put("b@x.com", Tab("u1"));

        Assert.That(model.Move("t1", "b@x.com"), Is.True);

        Assert.That(Ids(model, "a@x.com"), Is.EqualTo(new[] { "t2" }));
        Assert.That(Ids(model, "b@x.com"), Is.EqualTo(new[] { "u1", "t1" }));
        Assert.That(model.LoginOf("t1"), Is.EqualTo("b@x.com"));
    }

    [Test]
    public void A_move_with_an_unknown_tab_or_neighbour_changes_nothing()
    {
        var model = new TabsModel();
        model.Put("a@x.com", Tab("t1"));
        Assert.That(model.Move("nope", "a@x.com"), Is.False);
        Assert.That(model.Move("t1", "b@x.com", afterTabId: "nope"), Is.False);
        Assert.That(model.LoginOf("t1"), Is.EqualTo("a@x.com"));
    }

    [Test]
    public void Rename_recolor_and_status_report_a_change_once()
    {
        var model = new TabsModel();
        model.Put("a@x.com", Tab("t1"));
        var changes = 0;
        model.Changed += () => changes++;

        Assert.That(model.Rename("t1", "Build"), Is.True);
        Assert.That(model.Rename("t1", "Build"), Is.False);
        Assert.That(model.Recolor("t1", "#112233"), Is.True);
        Assert.That(model.SetStatus("t1", TabState.Busy), Is.True);
        Assert.That(model.Close("t1"), Is.True);
        Assert.That(model.Close("t1"), Is.False);

        Assert.That(changes, Is.EqualTo(4));
    }

    [Test]
    public void The_slice_holds_every_login_in_order_and_the_moves_in_flight()
    {
        var model = new TabsModel();
        model.Put("b@x.com", Tab("u1"));
        model.Put("a@x.com", Tab("t1") with { Kind = TabKind.Chat, Color = "#ABCDEF" });
        model.Moves.Begin(new MoveLock { SessionId = "s1", Repo = "Repo", FromEmail = "a@x.com", ToEmail = "b@x.com", ToName = "B", StartedUtc = T0, Tickets = ["X-T1"] });

        var slice = model.Slice();

        Assert.That(slice.Logins.Select(l => l.Login), Is.EqualTo(new[] { "a@x.com", "b@x.com" }));
        var t1 = slice.Logins[0].Tabs.Single();
        Assert.That((t1.Kind, t1.Color, t1.Node, t1.Provider, t1.Repo), Is.EqualTo((TabKind.Chat, "#ABCDEF", "node1", "claude", "Repo")));
        Assert.That(slice.PendingMoves, Has.Count.EqualTo(1));
        Assert.That((slice.PendingMoves[0].SessionId, slice.PendingMoves[0].ToLogin, slice.PendingMoves[0].Tickets.Single()), Is.EqualTo(("s1", "b@x.com", "X-T1")));
    }

    [Test]
    public void Pending_moves_lock_until_the_database_shows_and_then_ends_them()
    {
        var moves = new PendingMoveSet();
        var move = new MoveLock { SessionId = "s1", HostPid = 7, Repo = "Repo", ToName = "B", StartedUtc = T0, Tickets = ["X-T1"] };
        moves.Begin(move);
        Assert.That(moves.For("s1"), Is.Not.Null);
        Assert.That(moves.ForHost(7), Is.Not.Null);
        Assert.That(moves.ForTicket("x-t1"), Is.Not.Null);

        Assert.That(moves.Sync([move], T0), Is.Empty);
        Assert.That(moves.Sync([], T0.AddSeconds(5)).Single().SessionId, Is.EqualTo("s1"));
        Assert.That(moves.For("s1"), Is.Null);

        moves.Begin(move);
        moves.Sync([], T0 + PendingMoveSet.LocalGrace + TimeSpan.FromSeconds(1));
        Assert.That(moves.For("s1"), Is.Null);
    }

    [Test]
    public void Status_maps_lock_then_asking_then_goal_then_activity()
    {
        Assert.That(TabStatusRules.StateOf(TabActivity.Busy, locked: true, asking: true), Is.EqualTo(TabState.Locked));
        Assert.That(TabStatusRules.StateOf(TabActivity.Busy, asking: true, goal: true), Is.EqualTo(TabState.Asking));
        Assert.That(TabStatusRules.StateOf(TabActivity.Idle, goal: true), Is.EqualTo(TabState.Goal));
        Assert.That(TabStatusRules.StateOf(TabActivity.Busy), Is.EqualTo(TabState.Busy));
        Assert.That(TabStatusRules.StateOf(TabActivity.Idle), Is.EqualTo(TabState.Idle));
        Assert.That(TabStatusRules.StateOf(TabActivity.Disabled), Is.EqualTo(TabState.Disabled));
    }

    [Test]
    public void Lights_and_badges_follow_the_tab_rules()
    {
        Assert.That(TabStatusRules.StatusOf(false, true, null, null, 90, null).Light, Is.EqualTo(TabLight.Other));
        Assert.That(TabStatusRules.StatusOf(false, false, null, null, 90, null).Light, Is.EqualTo(TabLight.Bad));
        Assert.That(TabStatusRules.StatusOf(true, false, null, 90, 90, null).Word, Is.EqualTo("At its weekly stop line (90%)"));
        Assert.That(TabStatusRules.StatusOf(true, false, null, 10, 90, 98, 98).Word, Is.EqualTo("At its 5-hour cutoff (98%)"));
        Assert.That(TabStatusRules.StatusOf(true, false, null, 10, 90, 20).Light, Is.EqualTo(TabLight.Good));
        Assert.That(TabStatusRules.ApiStatusOf(true, outOfCredit: true).Light, Is.EqualTo(TabLight.Other));
        Assert.That(TabStatusRules.ActivityOf(true, pastCutoff: true, working: true, spending: false), Is.EqualTo(TabActivity.Disabled));
        Assert.That(TabStatusRules.ActivityOf(true, false, false, spending: true), Is.EqualTo(TabActivity.Busy));
        Assert.That(TabStatusRules.PastCutoffOf(null, 90, null, 98), Is.False);
        Assert.That(TabStatusRules.LockedWordOf(new LoginLock { Reason = LoginLocks.ReasonManual }), Is.EqualTo("Locked (by you)"));
        Assert.That(TabStatusRules.LockedWordOf(null), Is.Null);
    }

    [Test]
    public void A_blink_is_queued_per_step_crossed_and_spread_out()
    {
        var blinker = new TabBlinker("a@x.com");
        Assert.That(blinker.Count(1000, 100, T0), Is.Zero);
        Assert.That(blinker.Count(1350, 100, T0), Is.EqualTo(3));
        Assert.That(blinker.Grew, Is.True);
        Assert.That(blinker.Pending, Is.EqualTo(3));
        Assert.That(blinker.Count(10, 100, T0), Is.Zero);
    }
}
