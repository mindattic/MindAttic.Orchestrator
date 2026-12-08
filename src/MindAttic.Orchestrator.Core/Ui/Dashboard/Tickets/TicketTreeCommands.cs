namespace MindAttic.Orchestrator.Ui.Dashboard.Tickets;

/// <summary>Expands repo or ticket <paramref name="Id"/> in <paramref name="Login"/>'s ticket tree (none: the global login's).</summary>
public sealed record ExpandTicketCommand(string Id, string? Login = null)
{
    public const string Name = "cmd.tickets.expand";
}

/// <summary>Collapses repo or ticket <paramref name="Id"/> in <paramref name="Login"/>'s ticket tree.</summary>
public sealed record CollapseTicketCommand(string Id, string? Login = null)
{
    public const string Name = "cmd.tickets.collapse";
}

/// <summary>Expands ticket <paramref name="Id"/>'s repo and ancestors in <paramref name="Login"/>'s ticket tree (M.ORCH-T4062).</summary>
public sealed record RevealTicketCommand(string Id, string? Login = null)
{
    public const string Name = "cmd.tickets.reveal";
}

/// <summary>The ticket tree's commands (M.ORCH-T3872), declared and run on <see cref="DashboardModel.TicketTree"/>.</summary>
public static class TicketTreeCommands
{
    /// <summary>Declares and handles expand and collapse on <paramref name="commands"/>, each answering whether anything changed, and
    /// reveal, answering the ticket's repo and ancestors.</summary>
    public static void Add(DashboardCommands commands, TicketTreeModel tree)
    {
        commands.Declare<ExpandTicketCommand, bool>(ExpandTicketCommand.Name, "the Tickets tab's tree chevron (Electron)", p => Check(p.Id));
        commands.Handle<ExpandTicketCommand, bool>(ExpandTicketCommand.Name, p => tree.Expand(p.Login, p.Id));
        commands.Declare<CollapseTicketCommand, bool>(CollapseTicketCommand.Name, "the Tickets tab's tree chevron (Electron)", p => Check(p.Id));
        commands.Handle<CollapseTicketCommand, bool>(CollapseTicketCommand.Name, p => tree.Collapse(p.Login, p.Id));
        commands.Declare<RevealTicketCommand, Contract.TicketReveal?>(RevealTicketCommand.Name, "the Tickets tab's tickets/{id} and find by ID (Electron)", p => Check(p.Id));
        commands.Handle<RevealTicketCommand, Contract.TicketReveal?>(RevealTicketCommand.Name, p => tree.Reveal(p.Login, p.Id));
    }

    private static IEnumerable<string> Check(string? id) => string.IsNullOrWhiteSpace(id) ? ["Name a repo or a ticket."] : [];
}
