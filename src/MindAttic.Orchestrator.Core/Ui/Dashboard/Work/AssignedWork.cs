using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Tickets;
using MindAttic.Tickets.Log;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>A person's room for their tickets, the "Assigned to" picker's status light (M.ORCH-T668).</summary>
public enum PersonRoom
{
    NotSignedIn,
    OutOfRoom,
    HasRoom,
}

/// <summary>Which of a person's tickets a Queue tab lists (M.ORCH-T849).</summary>
public enum QueueGroup
{
    Active,
    Pending,
    Closed,
    WontDo,
}

/// <summary>A person's tickets split over the Queue's tabs (M.ORCH-T849): Active and Pending by whoever's login holds them now
/// (<see cref="TicketPins.IsOwn"/>, M.ORCH-T1450), Closed and Won't do by their pin.</summary>
public sealed record QueueGroups(
    IReadOnlyList<QueueItem> Active,
    IReadOnlyList<QueueItem> Pending,
    IReadOnlyList<ClosedTicket> Closed,
    IReadOnlyList<ClosedTicket> WontDo);

/// <summary>
/// The assigned-work rules (M.ORCH-T3687, from the WPF Tickets view, M.ORCH-T668/T842/T849): who has room, what a ticket's row
/// says, which tickets each list and Queue tab shows, and their headings. Pure: no UI, no reads.
/// </summary>
public static class AssignedWork
{
    /// <summary>The status light for a person: not signed in here, out of room (<paramref name="why"/> set) or has room.</summary>
    public static PersonRoom RoomOf(bool signedIn, string? why) =>
        !signedIn ? PersonRoom.NotSignedIn : why is null ? PersonRoom.HasRoom : PersonRoom.OutOfRoom;

    /// <summary>The status light's words.</summary>
    public static string RoomLabel(PersonRoom room) => room switch
    {
        PersonRoom.NotSignedIn => "Not signed in here",
        PersonRoom.OutOfRoom => "Out of room",
        _ => "Has room",
    };

    /// <summary>"week 40% left" from the week's used percent; empty when unknown.</summary>
    public static string WeekLeft(double? weekUsedPercent) =>
        weekUsedPercent is { } w ? $"week {Math.Max(0, 100 - w):0}% left" : "";

    /// <summary>The queue priority with its sign ("+2", "-1"), empty at the default 0.</summary>
    public static string PriorityText(int priority) => priority == 0 ? "" : priority.ToString("+#;-#");

    /// <summary>A ticket id as a sync key (M.ORCH-T1450): trimmed and upper-cased, so one ticket read in two cases is one row.</summary>
    public static string Key(string id) => id.Trim().ToUpperInvariant();

    /// <summary>"Waiting for Ryan: week at 97%" while <paramref name="item"/>'s user is out of room (<paramref name="outOfRoomOf"/>)
    /// and it isn't being worked; null otherwise.</summary>
    public static string? Waiting(QueueItem item, Func<string, string?> outOfRoomOf, Func<string, string> nameOf) =>
        item is { Assignee: { } who, IsAssigned: false } && outOfRoomOf(who) is { } why ? TicketPins.WaitingText(nameOf(who), why) : null;

    /// <summary>What's happening to a ticket on a person's Tickets view: waiting for its user, closed, being worked (and on which
    /// login), or what the queue says.</summary>
    public static string Status(QueueItem item, string? waiting, DateTime? closedUtc, Func<string, string> nameOf, DateTime now) => waiting ?? item switch
    {
        { Ticket.Status: TicketRules.WontDo } => "Won't do" + (closedUtc is { } w ? $", closed {Formatting.Ago(w, now)}" : ""),
        { Ticket.Status: TicketRules.Closed } => "Closed" + (closedUtc is { } c ? $" {Formatting.Ago(c, now)}" : ""),
        { Assignment: { } a, IsAssigned: true } => $"Being worked since {Formatting.Ago(a.StartedUtc, now)}" +
            (a.Account is { } on ? $" on {on}" : "") + (a.Model is { } model ? $" ({model})" : ""),
        { BlockedBy.Count: > 0 } => $"Waits for {string.Join(", ", item.BlockedBy)}",
        { MayWork: false } => "Waits for approval",
        { TooBig: true } => $"Too big for what's left ({item.Estimate})",
        { Assignee: { } who } => $"Dispatched only on {nameOf(who)}'s login",
        _ => item.Estimate is { } e ? $"~{Formatting.Tokens(e.Fresh)}" : "",
    };

    /// <summary>The tickets pinned to <paramref name="email"/>, in queue order; none for no email.</summary>
    public static IEnumerable<QueueItem> AssignedTo(IEnumerable<QueueItem> queue, string? email) =>
        queue.Where(q => email is not null && TicketPins.Same(q.Assignee, email));

    /// <summary>The unassigned queue, in queue order: pinned to nobody and not claimed.</summary>
    public static IEnumerable<QueueItem> Unassigned(IEnumerable<QueueItem> queue) =>
        queue.Where(q => q.Assignee is null && !q.IsAssigned);

    /// <summary><paramref name="email"/>'s tickets over the Queue's four tabs.</summary>
    public static QueueGroups Group(IEnumerable<QueueItem> queue, IEnumerable<ClosedTicket> closed, string? email)
    {
        List<QueueItem> mine = [.. queue.Where(q => TicketPins.IsOwn(q, email))];
        List<ClosedTicket> done = email is null ? [] : [.. closed.Where(c => TicketPins.Same(c.Assignee, email))];
        return new(
            [.. mine.Where(q => q.IsAssigned)],
            [.. mine.Where(q => !q.IsAssigned)],
            [.. done.Where(c => c.Ticket.Status == TicketRules.Closed)],
            [.. done.Where(c => c.Ticket.Status == TicketRules.WontDo)]);
    }

    /// <summary>"ASSIGNED TO RYAN · 3".</summary>
    public static string AssignedHeader(string loginName, int count) => $"ASSIGNED TO {loginName.ToUpperInvariant()} · {count}";

    /// <summary>"UNASSIGNED · 12".</summary>
    public static string UnassignedHeader(int count) => $"UNASSIGNED · {count}";

    /// <summary>What the view says when nothing is assigned to <paramref name="loginName"/>: how to assign them a ticket.</summary>
    public static string NoAssignedText(string loginName) =>
        $"Nothing is assigned to {loginName}. Assign a ticket to them in Tickets Desktop (Assign in Tickets below): it's then dispatched only on their login.";

    /// <summary>What an empty Queue tab says, worded for its group.</summary>
    public static string NoQueueTicketsText(QueueGroup group, string loginName) => group switch
    {
        QueueGroup.Active => $"Nothing assigned to {loginName} is being worked right now.",
        QueueGroup.Pending => $"Nothing assigned to {loginName} is waiting. Assign a ticket to them in Tickets Desktop (Assign in Tickets): it's then dispatched only on their login.",
        QueueGroup.Closed => $"Nothing assigned to {loginName} closed in the last {ClosedTicketSource.Window.TotalDays:0} days.",
        _ => $"Nothing assigned to {loginName} was closed as won't do in the last {ClosedTicketSource.Window.TotalDays:0} days.",
    };

    /// <summary>"No active tickets", a Queue tab's one muted line in the sidebar (M.ORCH-T1439).</summary>
    public static string EmptyText(string tabName) => $"No {tabName.ToLowerInvariant()} tickets";

    /// <summary>"Active: 3 tickets", a Queue tab's accessible name.</summary>
    public static string TabAccessibleName(string tabName, int count) => $"{tabName}: {count} ticket{(count == 1 ? "" : "s")}";
}
