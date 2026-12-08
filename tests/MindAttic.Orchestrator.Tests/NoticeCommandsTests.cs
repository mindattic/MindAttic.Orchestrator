using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The notice, notification and inbox commands (M.ORCH-T3785): declared on the dashboard's commands, their params checked
/// against what is shown, and acting on the model's own <see cref="NoticesModel"/>.</summary>
[TestFixture]
public sealed class NoticeCommandsTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel()
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    private static InboxRow Row(string kind, string id, string? milestone = null) =>
        InboxRow.Of(new OwnerInboxItem(kind, id, "A ticket", "Repo", Now, $"tickets ticket approve {id}")
        {
            TicketId = kind is OwnerInbox.SignIn ? null : id,
            MilestoneId = milestone,
            MilestoneItem = milestone is null ? null : id,
        }, Now);

    [Test]
    public void The_model_owns_one_notices_model_and_declares_the_three_commands()
    {
        var model = NewModel();

        Assert.That(model.Notices, Is.SameAs(model.Notices));
        foreach (var name in new[] { NoticesContract.Dismiss, NoticesContract.MarkRead, NoticesContract.InboxAct })
            Assert.That(model.Commands.Find(name), Is.Not.Null.And.Property(nameof(DashboardCommand.Handled)).True, name);
    }

    [Test]
    public async Task Dismissing_a_notice_checks_it_and_hides_it_until_its_message_changes()
    {
        var model = NewModel();
        var notice = new StatusNotice(true, "Disk is full", "", "disk-hold");

        var blank = await model.Commands.InvokeAsync(NoticesContract.Dismiss, new DismissNotice("", "Disk is full"));
        var done = await model.Commands.InvokeAsync(NoticesContract.Dismiss, JsonDocument.Parse("""{"id":"disk-hold","text":"Disk is full"}""").RootElement.Clone());

        Assert.That(blank.Problems.Single(), Does.Contain("notice"));
        Assert.That(done.ResultAs<bool>(), Is.True);
        Assert.That(model.Notices.Shown([notice], 10), Is.Empty);
        Assert.That(model.Notices.Shown([notice with { Text = "Disk is nearly full" }], 10), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Marking_toasts_read_needs_ids_and_deletes_their_shared_rows()
    {
        var model = NewModel();
        model.Notices.Publish("a", new ToastRow("Repo needs you", "Waiting.", "waiting", Now));

        var none = await model.Commands.InvokeAsync(NoticesContract.MarkRead, new MarkNotificationsRead([]));
        var blank = await model.Commands.InvokeAsync(NoticesContract.MarkRead, new MarkNotificationsRead(["a", " "]));
        var read = await model.Commands.InvokeAsync(NoticesContract.MarkRead, new MarkNotificationsRead(["a"]));
        var again = await model.Commands.InvokeAsync(NoticesContract.MarkRead, new MarkNotificationsRead(["a"]));

        Assert.That(none.Ok, Is.False);
        Assert.That(blank.Problems.Single(), Does.Contain("blank"));
        Assert.That(read.ResultAs<bool>(), Is.True);
        Assert.That(again.ResultAs<bool>(), Is.False);
        Assert.That(model.Notices.IsDeleted("a"), Is.True);
    }

    [Test]
    public async Task An_inbox_action_is_refused_for_a_row_not_shown_an_unknown_action_or_one_that_does_not_apply()
    {
        var model = NewModel();
        var approval = Row(OwnerInbox.Approval, "M.X-T1");
        model.Notices.Inbox = [approval];

        var notShown = await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct("approval|M.X-T9", InboxActions.Approve));
        var unknown = await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(approval.Key, "explode"));
        var wrong = await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(approval.Key, InboxActions.Release));
        var blank = await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(" ", InboxActions.Approve));

        Assert.That(notShown.Problems.Single(), Does.Contain("Nothing in the inbox"));
        Assert.That(unknown.Problems.Single(), Does.Contain("Not an inbox action"));
        Assert.That(wrong.Problems.Single(), Does.Contain("doesn't apply"));
        Assert.That(blank.Problems.Single(), Does.Contain("blank"));
    }

    [Test]
    public async Task Inbox_actions_say_what_they_did_or_why_not_and_leave_release_and_start_to_the_host()
    {
        var model = NewModel();
        var approval = Row(OwnerInbox.Approval, "M.X-T1");
        var stale = Row(OwnerInbox.Stale, "M.X-T2");
        var addition = Row(OwnerInbox.MilestoneAddition, "M.X-T3", "M.X-M1");
        model.Notices.Inbox = [approval, stale, addition];

        var release = (await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(stale.Key, InboxActions.Release))).ResultAs<InboxActed>();
        var nobody = (await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(addition.Key, InboxActions.DeclineAddition))).ResultAs<InboxActed>();
        var noDb = (await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(approval.Key, InboxActions.Approve))).ResultAs<InboxActed>();
        var workNoDb = (await model.Commands.InvokeAsync(NoticesContract.InboxAct, new InboxAct(approval.Key, InboxActions.WorkNow))).ResultAs<InboxActed>();

        Assert.That(release, Is.EqualTo(new InboxActed("", false, Release: "M.X-T2")));
        Assert.That(nobody!.Changed, Is.False);
        Assert.That(nobody.Message, Does.StartWith("Decline failed: nobody is signed in"));
        Assert.That(noDb!.Changed, Is.False);
        Assert.That(noDb.Message, Does.StartWith("Approve failed:"));
        Assert.That(workNoDb!.Start, Is.Null);
        Assert.That(workNoDb.Message, Does.StartWith("Failed:"));
    }

    [Test]
    public void Work_it_now_says_why_a_ticket_cannot_start_yet()
    {
        Assert.That(InboxCommands.WhyNotStart("M.X-T1", null), Does.Contain("isn't in the queue yet"));
    }
}
