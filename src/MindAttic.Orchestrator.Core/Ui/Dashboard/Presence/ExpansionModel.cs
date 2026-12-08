using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Presence;

/// <summary>
/// The sidebar's expanded nodes, shared by every mesh node (M.ORCH-T2937): each machine's login nodes and each other machine's pane
/// keep their state in the shared UI state's <c>sidebar/expand/{machine}|{login}</c> rows, a login keyed by its email so every node's
/// section of a machine reads the same row (M.ORCH-T3555). A row pushed from another node is reported on the scheduler as
/// <see cref="Changed"/>, a login moved as <see cref="LoginOrderChanged"/>.
/// </summary>
public sealed class ExpansionModel
{
    public ExpansionModel(MeshUiReplica? replica, IUiScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        Nodes = new MeshNodeExpansion(replica);
        Nodes.Changed += (_, node) => scheduler.Post(() => Changed?.Invoke(this, node));
        Nodes.LoginOrderChanged += (_, machine) => scheduler.Post(() => LoginOrderChanged?.Invoke(this, machine));
    }

    /// <summary>Every node's expanded state and each machine's login order.</summary>
    public MeshNodeExpansion Nodes { get; }

    /// <summary>Raised on the scheduler when a node's shared row changed: its machine, and its login (null for the machine's pane).</summary>
    public event EventHandler<(string Machine, string? Login)>? Changed;

    /// <summary>Raised on the scheduler when where a login sits in a machine's group changed (M.ORCH-T2947).</summary>
    public event EventHandler<string>? LoginOrderChanged;

    /// <summary>Runs <see cref="SetExpandedCommand"/>: writes the node's shared row.</summary>
    public void SetExpanded(SetExpandedCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Login is null) Nodes.SetNode(command.Machine, command.Expanded);
        else Nodes.Set(command.Machine, command.Login, command.Expanded);
    }

    /// <summary>The shared expanded state of <paramref name="email"/>'s node on <paramref name="machine"/> (the global login's old
    /// key with no email counting for <paramref name="globalEmail"/>), else <paramref name="fallback"/>; with none chosen on any node
    /// yet, <paramref name="fallback"/> is written there so every other node's section draws it the same.</summary>
    public bool ShowShared(string machine, string email, string? globalEmail, bool fallback)
    {
        var open = Nodes.Shared(machine, email, globalEmail) ?? fallback;
        Nodes.Set(machine, email, open);
        return open;
    }
}
