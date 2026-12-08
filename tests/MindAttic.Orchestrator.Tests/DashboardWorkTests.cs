using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Tickets;
using MindAttic.Orchestrator.Ui.Dashboard.Work;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3687: assigned work, the agents list and the repo tiles and queue rows run in Core with no WPF:
/// <see cref="AssignedWork"/> says who has room, what each ticket's row says and which list and Queue tab it's on;
/// <see cref="AgentRows"/> builds each login's agent rows; <see cref="RepoTiles"/> words a repo's card and a queue row.</summary>
public sealed class DashboardWorkTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static QueueItem Item(string id, string status = "open", string? assignee = null, Assignment? assignment = null) =>
        new("A", @"D:\W\A", new Ticket(id, "2026-12-01", "feature", status, $"Title of {id}", ""), 0, assignment, false)
        { Assignee = assignee, Approved = true };

    [Test]
    public void A_person_s_room_is_their_status_light()
    {
        Assert.That(AssignedWork.RoomOf(signedIn: false, null), Is.EqualTo(PersonRoom.NotSignedIn));
        Assert.That(AssignedWork.RoomOf(signedIn: true, "week at 97%"), Is.EqualTo(PersonRoom.OutOfRoom));
        Assert.That(AssignedWork.RoomOf(signedIn: true, null), Is.EqualTo(PersonRoom.HasRoom));
        Assert.That(PersonEntry.Of("a@b.com", "Ann", "", "week at 97%", true).RoomLabel, Is.EqualTo("Out of room"));
        Assert.That(AssignedWork.WeekLeft(60), Is.EqualTo("week 40% left"));
        Assert.That(AssignedWork.WeekLeft(120), Is.EqualTo("week 0% left"));
        Assert.That(AssignedWork.WeekLeft(null), Is.Empty);
    }

    [Test]
    public void A_ticket_waits_for_its_user_only_while_they_are_out_of_room_and_it_is_not_worked()
    {
        var pinned = Item("A-T1", assignee: "ann@b.com");
        Assert.That(AssignedWork.Waiting(pinned, _ => "week at 97%", _ => "Ann"), Is.EqualTo("Waiting for Ann: week at 97%"));
        Assert.That(AssignedWork.Waiting(pinned, _ => null, _ => "Ann"), Is.Null);
        Assert.That(AssignedWork.Status(pinned, null, null, _ => "Ann", Now), Is.EqualTo("Dispatched only on Ann's login"));
        Assert.That(AssignedWork.Status(Item("A-T2", status: TicketRules.Closed), null, Now.AddHours(-2), e => e, Now), Does.StartWith("Closed "));
        Assert.That(AssignedWork.Status(Item("A-T3") with { Approved = false }, null, null, e => e, Now), Is.EqualTo("Waits for approval"));
    }

    [Test]
    public void The_queue_splits_by_who_holds_each_ticket_and_closed_ones_by_their_pin()
    {
        var worked = Item("A-T1", assignment: new Assignment("A-T1", "A", @"D:\W\A", "Claude", Now, false) { Account = "ann@b.com" });
        var waiting = Item("A-T2", assignee: "ann@b.com");
        var others = Item("A-T3", assignee: "bob@b.com");
        var free = Item("A-T4");
        ClosedTicket closed = new("A", new Ticket("A-T5", "2026-12-01", "chore", TicketRules.Closed, "done", ""), "ann@b.com", Now);
        ClosedTicket wontDo = new("A", new Ticket("A-T6", "2026-12-01", "chore", TicketRules.WontDo, "dropped", ""), "ann@b.com", Now);

        var groups = AssignedWork.Group([worked, waiting, others, free], [closed, wontDo], "ann@b.com");
        Assert.That(groups.Active.Select(q => q.Id), Is.EqualTo(new[] { "A-T1" }));
        Assert.That(groups.Pending.Select(q => q.Id), Is.EqualTo(new[] { "A-T2" }));
        Assert.That(groups.Closed.Select(c => c.Id), Is.EqualTo(new[] { "A-T5" }));
        Assert.That(groups.WontDo.Select(c => c.Id), Is.EqualTo(new[] { "A-T6" }));
        Assert.That(AssignedWork.Group([worked], [closed], null).Active, Is.Empty, "no login, no tickets");
        Assert.That(AssignedWork.AssignedTo([worked, waiting, others], "ANN@b.com").Select(q => q.Id), Is.EqualTo(new[] { "A-T2" }));
        Assert.That(AssignedWork.Unassigned([worked, waiting, free]).Select(q => q.Id), Is.EqualTo(new[] { "A-T4" }));
        Assert.That(AssignedWork.Key(" m.orch-t1 "), Is.EqualTo("M.ORCH-T1"));
    }

    [Test]
    public void The_assigned_slice_lists_the_unassigned_queue_on_the_global_login_only()
    {
        PersonEntry[] people = [PersonEntry.Of("ann@b.com", "Ann", "", "week at 97%", true)];
        var slice = AssignedSlice.Of(people, [("ann@b.com", false), ("root@b.com", true)],
            [Item("A-T1", assignee: "ann@b.com"), Item("A-T2")], [], id => id == "A-T1" ? "first" : null, Now);

        var ann = slice.Logins[0];
        Assert.That(ann.Assigned.Single().Waiting, Is.EqualTo("Waiting for Ann: week at 97%"));
        Assert.That(ann.Assigned.Single().Name, Is.EqualTo("first"));
        Assert.That(ann.Pending.Select(t => t.Id), Is.EqualTo(new[] { "A-T1" }));
        Assert.That(ann.Unassigned, Is.Empty);
        Assert.That(slice.Logins[1].Unassigned.Select(t => t.Id), Is.EqualTo(new[] { "A-T2" }));
    }

    [Test]
    public void Headings_and_empty_lines_name_the_person()
    {
        Assert.That(AssignedWork.AssignedHeader("Ryan", 3), Is.EqualTo("ASSIGNED TO RYAN · 3"));
        Assert.That(AssignedWork.UnassignedHeader(12), Is.EqualTo("UNASSIGNED · 12"));
        Assert.That(AssignedWork.NoQueueTicketsText(QueueGroup.Active, "Ryan"), Is.EqualTo("Nothing assigned to Ryan is being worked right now."));
        Assert.That(AssignedWork.EmptyText("Pending"), Is.EqualTo("No pending tickets"));
        Assert.That(AssignedWork.TabAccessibleName("Active", 1), Is.EqualTo("Active: 1 ticket"));
        Assert.That(AssignedWork.PriorityText(2), Is.EqualTo("+2"));
        Assert.That(AssignedWork.PriorityText(0), Is.Empty);
    }

    [Test]
    public void Each_login_lists_its_own_agents_running_first_then_newest()
    {
        Agent A(string id, string owner, string state, int ageMinutes) =>
            new() { Id = id, Role = "implementer", Owner = owner, State = state, CreatedUtc = Now.AddMinutes(-ageMinutes) };
        Agent[] agents = [A("agt-1", "ann@b.com", AgentBook.Idle, 1), A("agt-2", "ANN@b.com", AgentBook.Running, 5),
            A("agt-3", "ann@b.com", AgentBook.Idle, 0), A("agt-4", "bob@b.com", AgentBook.Running, 0)];

        var slice = AgentRows.Slice(agents, ["ann@b.com", "bob@b.com", "cy@b.com"], Now);
        Assert.That(slice[0].Agents.Select(a => a.Id), Is.EqualTo(new[] { "agt-2", "agt-3", "agt-1" }));
        Assert.That(slice[1].Agents.Select(a => a.Id), Is.EqualTo(new[] { "agt-4" }));
        Assert.That(slice[2].Agents, Is.Empty);
        Assert.That(AgentRows.For(agents, null, Now), Is.Empty);
        Assert.That(AgentRows.StateOrder("unknown"), Is.EqualTo(AgentBook.States.Count));
    }

    [Test]
    public void An_agent_row_says_its_state_unit_and_heartbeat()
    {
        var row = AgentRows.Of(new Agent { Id = "agt-1", Role = "reviewer", State = AgentBook.Running, Unit = "M.ORCH-T12", HeartbeatUtc = Now.AddMinutes(-2) }, Now);
        Assert.That(row.IsRunning, Is.True);
        Assert.That(row.Line, Does.StartWith("running · M.ORCH-T12 · "));
        Assert.That(row.Tip, Does.Contain("On M.ORCH-T12").And.Contain("Role: reviewer"));

        var quiet = AgentRows.Of(new Agent { Id = "agt-2", Role = "reviewer" }, Now);
        Assert.That(quiet.Heartbeat, Is.EqualTo("no heartbeat"));
        Assert.That(quiet.Line, Is.EqualTo("idle · no heartbeat"));
        Assert.That(quiet.Tip, Does.Contain("On no unit").And.Contain("No heartbeat yet"));
        Assert.That(quiet.Key, Is.Not.EqualTo(row.Key));
    }

    [Test]
    public void A_repo_tile_words_its_state_and_activity()
    {
        var quiet = new RepoStatus("A", @"D:\W\A", RepoState.Dormant, [], [], [new Ticket("A-T1", "2026-12-01", "chore", "open", "Fix the build", "")], null, new TokenUsage(0, 0, 0, 0));
        Assert.That(RepoTiles.StateLabel(RepoState.Dormant, 1), Is.EqualTo("Has tickets"));
        Assert.That(RepoTiles.StateLabel(RepoState.Waiting, 0), Is.EqualTo("Needs you"));
        Assert.That(RepoTiles.Subtitle(quiet, Now), Is.EqualTo("1 open ticket"));
        Assert.That(RepoTiles.Subtitle(null, Now), Is.Empty);
        Assert.That(RepoTiles.Headline(quiet, Now), Is.EqualTo("No agent activity on record."));
        Assert.That(RepoTiles.Headline(quiet with { LastActivityUtc = Now }, Now), Is.EqualTo("Quiet. Last agent activity just now."));
        Assert.That(RepoTiles.Matches("A", quiet, "build"), Is.True);
        Assert.That(RepoTiles.Matches("A", quiet, "zzz"), Is.False);
        Assert.That(RepoTiles.Of(quiet, Now), Is.EqualTo(new RepoTileEntry("A", @"D:\W\A", RepoState.Dormant, 1, 0, "", "Has tickets", "1 open ticket", "No agent activity on record.")));
    }

    [Test]
    public void A_queue_row_says_its_move_block_worker_or_why_it_is_next()
    {
        Assert.That(RepoTiles.QueueStatus(Item("A-T1"), "Moving to Ann", null, null, Now), Is.EqualTo("Moving to Ann"));
        Assert.That(RepoTiles.QueueStatus(Item("A-T1") with { BlockedBy = ["A-T0"] }, null, null, null, Now), Is.EqualTo("Waits for A-T0"));
        var next = Item("A-T2");
        var row = RepoTiles.Row(next, 1, new Proposal(next, "top priority"), null, null, Now);
        Assert.That((row.IsNext, row.Reason, row.Status), Is.EqualTo((true, "top priority", "Next up")));
        var worked = Item("A-T3", assignment: new Assignment("A-T3", "A", @"D:\W\A-T3", "Claude", Now, true));
        Assert.That(RepoTiles.OldWorktree(worked.Assignment!), Is.True);
        Assert.That(RepoTiles.QueueStatus(worked, null, null, "redelegated", Now), Does.StartWith("Claude since ").And.EndWith(" · old worktree · redelegated"));
    }
}
