using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Notices, shared toasts, waiting CLIs and the inbox's rows run in Core without WPF (M.ORCH-T3684): dedupe, expiry and
/// badges.</summary>
[TestFixture]
public sealed class NoticesModelTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Default = TimeSpan.FromMinutes(2);

    private sealed class RecordingScheduler : IUiScheduler
    {
        public readonly List<Action> Posted = [];
        public void Post(Action work) => Posted.Add(work);
        public void PostIdle(Action work) => Posted.Add(work);
        public void RunAll() { foreach (var work in Posted.ToList()) work(); Posted.Clear(); }
    }

    private static (NoticesModel Model, MeshUiReplica Replica, RecordingScheduler Scheduler, Func<int> Ticks) NewModel()
    {
        var replica = new MeshUiReplica(null);
        var scheduler = new RecordingScheduler();
        var ticks = 0;
        return (new NoticesModel(replica, () => ticks++, scheduler), replica, scheduler, () => ticks);
    }

    private static ToastRow Row(int secondsAgo, double? lifetime = null) =>
        new("Repo needs you", "Waiting.", "waiting", Now.AddSeconds(-secondsAgo), lifetime);

    [Test]
    public void A_toast_is_published_once_and_raised_as_an_event()
    {
        var (model, replica, scheduler, ticks) = NewModel();
        var raised = new List<ToastEvent>();
        model.ToastRaised += (_, e) => raised.Add(e);

        Assert.That(model.Publish("a", Row(0)), Is.True);
        Assert.That(model.Publish("a", Row(0) with { Text = "again" }), Is.False);
        scheduler.RunAll();
        Assert.Multiple(() =>
        {
            Assert.That(SharedToastRows.Parse(replica.Value(SharedToastRows.Key("a")))?.Text, Is.EqualTo("Waiting."));
            Assert.That(raised.Select(e => e.Id), Is.EqualTo(new[] { "a" }));
            Assert.That(ticks(), Is.EqualTo(1));
        });
    }

    [Test]
    public void Marking_toasts_read_deletes_their_rows_and_skips_unknown_ones()
    {
        var (model, _, _, ticks) = NewModel();
        model.Publish("a", Row(0));
        model.Publish("b", Row(0));

        Assert.That(model.MarkRead(["a", "nope"]), Is.True);
        Assert.That(model.MarkRead(["nope"]), Is.False);
        Assert.Multiple(() =>
        {
            Assert.That(model.IsDeleted("a"), Is.True);
            Assert.That(model.IsDeleted("b"), Is.False);
            Assert.That(model.Live(Now, Default, 10, out _).Select(t => t.Id), Is.EqualTo(new[] { "b" }));
            Assert.That(ticks(), Is.EqualTo(3));
        });
    }

    [Test]
    public void Live_toasts_expire_by_lifetime_and_cap_newest_first()
    {
        var (model, _, _, _) = NewModel();
        model.Publish("old", Row(60));
        model.Publish("new", Row(5));
        model.Publish("expired", Row(200));
        model.Publish("long", Row(600, lifetime: 900));

        var live = model.Live(Now, Default, 2, out var expired);
        var slice = model.Notifications(Now, Default, 2);
        Assert.Multiple(() =>
        {
            Assert.That(live.Select(t => t.Id), Is.EqualTo(new[] { "new", "old" }));
            Assert.That(expired, Is.EquivalentTo(new[] { "expired", "long" }));
            Assert.That(slice.Toasts.Select(t => t.Id), Is.EqualTo(new[] { "new", "old" }));
            Assert.That(slice.Badge, Is.EqualTo("2"));
            Assert.That(slice.Title, Is.EqualTo("Notifications (2)"));
        });
    }

    [Test]
    public void A_dismissed_notice_stays_hidden_until_its_message_changes()
    {
        var (model, _, _, ticks) = NewModel();
        var down = new StatusNotice(true, "Mesh down for 2 min", "", "mesh-down");
        var plain = new StatusNotice(false, "No id", "");
        model.Dismiss(down);
        model.Dismiss(plain);

        Assert.Multiple(() =>
        {
            Assert.That(model.Shown([down, plain], 10), Is.EqualTo(new[] { plain }));
            Assert.That(model.Shown([down with { Text = "Mesh down for 5 min" }, plain], 10), Has.Count.EqualTo(2));
            Assert.That(model.Shown([down with { Text = "changed" }, plain], 1), Has.Count.EqualTo(1));
            Assert.That(ticks(), Is.EqualTo(1));
        });
    }

    [Test]
    public void The_notices_slice_reads_its_level_count_and_tooltip()
    {
        var error = new StatusNotice(true, "Disk full", "", "disk-hold");
        var warning = new StatusNotice(false, "Tickets loading", "", "tickets-loading");
        Assert.Multiple(() =>
        {
            Assert.That(NoticesSlice.Of([]).Level, Is.EqualTo("none"));
            Assert.That(NoticesSlice.Of([]).CountText, Is.Empty);
            Assert.That(NoticesSlice.Of([]).ToolTip, Is.EqualTo("No problems or warnings"));
            Assert.That(NoticesSlice.Of([warning]).Level, Is.EqualTo("warning"));
            Assert.That(NoticesSlice.Of([warning]).ToolTip, Is.EqualTo("1 problem or warning: click to read it in full"));
            Assert.That(NoticesSlice.Of([error, warning]).Level, Is.EqualTo("error"));
            Assert.That(NoticesSlice.Of([error, warning]).CountText, Is.EqualTo("2"));
            Assert.That(StatusNotices.Text([error]), Is.EqualTo("[Error] Disk full"));
        });
    }

    [Test]
    public void Badges_are_empty_at_none_and_cap_past_99()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NoticeBadges.Badge(0), Is.Empty);
            Assert.That(NoticeBadges.Badge(-1), Is.Empty);
            Assert.That(NoticeBadges.Badge(99), Is.EqualTo("99"));
            Assert.That(NoticeBadges.Badge(100), Is.EqualTo("99+"));
            Assert.That(NoticeBadges.NotificationsTitle(0), Is.EqualTo("Notifications"));
            Assert.That(NoticeBadges.InboxTitle(3), Is.EqualTo("Inbox (3)"));
            Assert.That(InboxSlice.Of([]).ToolTip, Is.EqualTo("Inbox: nothing is waiting on you"));
            Assert.That(WaitingSlice.Of(["a", "b"]).Text, Is.EqualTo("2 waiting"));
            Assert.That(WaitingSlice.Of([]).ToolTip, Is.Empty);
        });
    }

    [Test]
    public void A_waiting_cli_keeps_its_first_seen_time_and_a_new_wait_starts_over()
    {
        var waiting = new WaitingClis();
        var first = waiting.Update(["b", "a", "a"], Now);
        var later = waiting.Update(["c", "a"], Now.AddMinutes(1));
        var again = waiting.Update(["b", "c"], Now.AddMinutes(2));
        Assert.Multiple(() =>
        {
            Assert.That(first.Select(w => w.Key), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(later, Is.EqualTo(new[] { ("a", Now), ("c", Now.AddMinutes(1)) }));
            Assert.That(again, Is.EqualTo(new[] { ("c", Now.AddMinutes(1)), ("b", Now.AddMinutes(2)) }));
            Assert.That(WaitingClis.NextIndex(["a", "b", "c"], "c"), Is.EqualTo(0));
            Assert.That(WaitingClis.NextIndex(["a", "b"], "a"), Is.EqualTo(1));
            Assert.That(WaitingClis.NextIndex(["a"], "zzz"), Is.EqualTo(0));
            Assert.That(WaitingClis.NextIndex([], null), Is.Null);
        });
    }

    [Test]
    public void An_inbox_row_allows_only_its_kinds_actions()
    {
        var approval = InboxRow.Of(new OwnerInboxItem(OwnerInbox.Approval, "M.ORCH-T1", "Do it", "Repo.A", Now.AddHours(-2), "tickets ticket approve M.ORCH-T1") { TicketId = "M.ORCH-T1" }, Now);
        var stale = InboxRow.Of(new OwnerInboxItem(OwnerInbox.Stale, "M.ORCH-T2", "Quiet", null, null, "release") { TicketId = "M.ORCH-T2" }, Now);
        var signIn = InboxRow.Of(new OwnerInboxItem(OwnerInbox.SignIn, "a@b.c", "Sign in", null, null, "claude login"), Now);
        Assert.Multiple(() =>
        {
            Assert.That(approval.Key, Is.EqualTo($"{OwnerInbox.Approval}|M.ORCH-T1"));
            Assert.That(approval.Where, Does.StartWith("Repo.A · "));
            Assert.That(approval.Allows(InboxActions.Approve), Is.True);
            Assert.That(approval.Allows(InboxActions.WorkNow), Is.True);
            Assert.That(approval.Allows(InboxActions.Delegate), Is.True);
            Assert.That(approval.Allows(InboxActions.Release), Is.False);
            Assert.That(stale.Allows(InboxActions.Release), Is.True);
            Assert.That(stale.Allows(InboxActions.Approve), Is.False);
            Assert.That(stale.Where, Is.Empty);
            Assert.That(signIn.IsTicket, Is.False);
            Assert.That(signIn.Allows(InboxActions.Delegate), Is.False);
            Assert.That(signIn.Allows("nonsense"), Is.False);
            Assert.That(signIn.AccessibleName, Is.EqualTo($"{OwnerInbox.KindLabel(OwnerInbox.SignIn)}: a@b.c. Sign in. claude login"));
        });
    }
}
