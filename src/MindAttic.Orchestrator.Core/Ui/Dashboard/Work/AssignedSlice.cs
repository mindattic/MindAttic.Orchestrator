using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Tickets;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>A person in the "Assigned to" picker (M.ORCH-T668): their login (null for "Unassigned"), name, the text after it
/// ("week 40% left"), why they can't take their tickets now (null while they have room) and their status light.</summary>
public sealed record PersonEntry(string? Email, string Name, string Trailing, string? OutOfRoom, PersonRoom Room)
{
    /// <summary>The status light's words.</summary>
    public string RoomLabel => AssignedWork.RoomLabel(Room);

    /// <summary>A person with their room's status light set from <paramref name="signedIn"/> and <paramref name="why"/>.</summary>
    public static PersonEntry Of(string? email, string name, string trailing, string? why, bool signedIn) =>
        new(email, name, trailing, why, AssignedWork.RoomOf(signedIn, why));
}

/// <summary>A ticket on a person's Tickets view or Queue: its id, repo, type, title, signed priority, friendly name (null with
/// none yet), the CLI session claiming it (null for none), who it's assigned to (null for nobody), why it waits (null when it
/// doesn't) and its status line.</summary>
public sealed record WorkTicket(
    string Id,
    string Repo,
    string Type,
    string Summary,
    string Priority,
    string? Name,
    string? SessionId,
    string? Assignee,
    string? Waiting,
    string Status)
{
    /// <summary><paramref name="item"/> as a row: <paramref name="closedUtc"/> for a closed one, its user's room from
    /// <paramref name="outOfRoomOf"/>, names from <paramref name="nameOf"/> and friendly names from <paramref name="friendlyName"/>.</summary>
    public static WorkTicket Of(QueueItem item, DateTime? closedUtc, Func<string, string?> outOfRoomOf, Func<string, string> nameOf,
        Func<string, string?> friendlyName, DateTime now)
    {
        var waiting = AssignedWork.Waiting(item, outOfRoomOf, nameOf);
        return new(item.Id, item.Repo, item.Ticket.Type, item.Ticket.Summary, AssignedWork.PriorityText(item.Priority), friendlyName(item.Id),
            item.Assignment?.CliSession, item.Assignee, waiting, AssignedWork.Status(item, waiting, closedUtc, nameOf, now));
    }
}

/// <summary>One login's assigned work: the tickets pinned to it, the unassigned queue (the global login's only, M.ORCH-T842)
/// and its Queue's four tabs (M.ORCH-T849).</summary>
public sealed record LoginAssigned(
    string Login,
    IReadOnlyList<WorkTicket> Assigned,
    IReadOnlyList<WorkTicket> Unassigned,
    IReadOnlyList<WorkTicket> Active,
    IReadOnlyList<WorkTicket> Pending,
    IReadOnlyList<WorkTicket> Closed,
    IReadOnlyList<WorkTicket> WontDo);

/// <summary>The assigned slice: every person of the picker and each login's assigned work.</summary>
public sealed record AssignedSlice(IReadOnlyList<PersonEntry> People, IReadOnlyList<LoginAssigned> Logins)
{
    public static AssignedSlice Empty { get; } = new([], []);

    /// <summary>The slice for <paramref name="logins"/> (the global login's flagged) from the plan's <paramref name="queue"/> and
    /// the recently <paramref name="closed"/> tickets, with <paramref name="people"/>' room and names.</summary>
    public static AssignedSlice Of(IReadOnlyList<PersonEntry> people, IEnumerable<(string Login, bool IsGlobal)> logins,
        IReadOnlyList<QueueItem> queue, IReadOnlyList<ClosedTicket> closed, Func<string, string?> friendlyName, DateTime now)
    {
        string? OutOfRoomOf(string email) => people.FirstOrDefault(p => TicketPins.Same(p.Email, email))?.OutOfRoom;
        string NameOf(string email) => people.FirstOrDefault(p => TicketPins.Same(p.Email, email))?.Name ?? email;
        WorkTicket Open(QueueItem q) => WorkTicket.Of(q, null, OutOfRoomOf, NameOf, friendlyName, now);
        WorkTicket Done(ClosedTicket c) => WorkTicket.Of(c.AsItem(), c.ClosedUtc, OutOfRoomOf, NameOf, friendlyName, now);
        return new(people, [.. logins.Select(l =>
        {
            var groups = AssignedWork.Group(queue, closed, l.Login);
            return new LoginAssigned(l.Login,
                [.. AssignedWork.AssignedTo(queue, l.Login).Select(Open)],
                l.IsGlobal ? [.. AssignedWork.Unassigned(queue).Select(Open)] : [],
                [.. groups.Active.Select(Open)], [.. groups.Pending.Select(Open)],
                [.. groups.Closed.Select(Done)], [.. groups.WontDo.Select(Done)]);
        })]);
    }
}
