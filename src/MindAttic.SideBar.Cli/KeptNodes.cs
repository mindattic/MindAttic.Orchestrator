using MindAttic.SideBar.Mesh.Transport;
using Spectre.Console;

/// <summary>
/// The members' own machines in the mesh as this machine's signed roster names them (M.ORCH-T5007, docs/MESH_ARCHITECTURE.md section l), so
/// <c>mesh deploy</c> skips them and <c>node update|install|exec</c> don't start. A courtesy to the sender: the kept node refuses by itself.
/// </summary>
internal sealed class KeptNodes(RosterBody? roster)
{
    /// <summary>What the roster held here says, or why it can't be told whose the machines are. No roster is no kept nodes.</summary>
    internal static (KeptNodes? Nodes, string? Problem) Read(RosterStore? store = null)
    {
        store ??= new RosterStore(RosterStore.DefaultFile);
        return store.Unreadable ? (null, "This machine's mesh roster can't be read, so it can't tell a member's own machine from yours; nothing was sent.") : (new(store.Roster), null);
    }

    /// <summary>Whether the mesh has any member's own machine, so there is a keeper to tell of an update.</summary>
    internal bool Any => roster?.Members.Any(m => m.Keeper is not null && !roster.Refuses(m.NodeId, DateTimeOffset.UtcNow)) == true;

    /// <summary>The member who keeps <paramref name="machine"/> (a tailnet name's first label counts), null for the owner's own.</summary>
    internal string? KeeperOf(string machine)
    {
        var now = DateTimeOffset.UtcNow;
        var name = machine.Trim().Split('.')[0];
        return roster?.Members.FirstOrDefault(m => m.Keeper is not null && !roster.Refuses(m.NodeId, now)
            && string.Equals(m.Machine.Trim().Split('.')[0], name, StringComparison.OrdinalIgnoreCase))?.Keeper;
    }

    /// <summary>Says why nothing may be run on <paramref name="machine"/> from here and returns true, or false when it may.</summary>
    internal static bool Refused(string machine)
    {
        var (nodes, problem) = Read();
        if (problem is null && nodes!.KeeperOf(machine) is { } keeper) problem = $"{machine} is {keeper}'s own machine: only they install, update or run anything on it.";
        if (problem is null) return false;
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(problem)}[/]");
        return true;
    }
}
