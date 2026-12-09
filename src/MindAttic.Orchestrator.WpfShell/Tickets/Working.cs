using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>
/// What a worked leaf's badge shows (M.ORCH-T4522), as Electron's working.ts: its CLI tab's title, its login's colour, its
/// node's name, and where a click goes (cli/{session} when that CLI is a tab on this machine; null when it runs elsewhere or
/// isn't known).
/// </summary>
public sealed record WorkingView(string Title, string? Colour, string? Node, string? Login, OrchestratorRoute? Route)
{
    /// <summary>Who works it, on which node and in which CLI, and what a click does.</summary>
    public string Tip
    {
        get
        {
            var who = string.Join(" ", new[] { Login is null ? null : $"by {Login}", Node is null ? null : $"on {Node}" }.OfType<string>());
            var where = Route is null ? "" : $"; click to open {Title} in Code";
            return $"Being worked{(who.Length > 0 ? $" {who}" : "")}{where}";
        }
    }

    public bool HasNode => Node is not null;

    public bool CanOpen => Route is not null;

    public string Name => $"{Title} {Node}".Trim();
}

public static class Working
{
    /// <summary>
    /// The badge of a worked leaf from its mark, the sidebar slice (which machine lists that session, and the tab's title)
    /// and the logins slice (the login's colour). A session this machine lists opens its CLI; one another node lists is
    /// named by that node and opens nothing here.
    /// </summary>
    public static WorkingView ViewOf(TicketWorker worker, SidebarSlice? sidebar, LoginsSlice? logins)
    {
        var login = worker.Login;
        var colour = login is null
            ? null
            : logins?.Logins.FirstOrDefault(card => string.Equals(card.Email, login, StringComparison.OrdinalIgnoreCase))?.Color;
        var session = worker.Session;
        var listed = session is null || sidebar is null
            ? default
            : sidebar.Machines
                .SelectMany(machine => machine.Logins.SelectMany(l => l.Clis.Select(cli => (Machine: machine, Cli: cli))))
                .FirstOrDefault(entry => entry.Cli.TabId == session);
        var node = listed.Machine?.Name
            ?? sidebar?.Machines.FirstOrDefault(machine => machine.NodeId == worker.Node)?.Name
            ?? worker.Node;
        return new(
            listed.Cli?.Title ?? "working",
            colour,
            node,
            login,
            session is not null && listed.Machine is { IsThis: true } ? new OrchestratorRoute.Cli(session) : null);
    }
}
