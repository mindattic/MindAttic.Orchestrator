using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

public sealed partial class MainViewModel
{
    // ── The sidebar's expanded nodes, shared by every mesh node (M.ORCH-T2937) ──
    // Each machine's login nodes and each other machine's pane keep their expanded state in the shared UI state; a row pushed from
    // another node re-reads that one node in place, never rebuilding the tree. Being selected expands a login here alone.

    private MeshNodeExpansion? meshExpansion;

    /// <summary>Every sidebar node's expanded state (one, on the root).</summary>
    internal MeshNodeExpansion MeshExpansion => root?.MeshExpansion ?? LazyInitializer.EnsureInitialized(ref meshExpansion, () =>
    {
        var expansion = dashboard.Expansion;
        expansion.Changed += (_, node) => ApplyExpansion(node.Machine, node.Login);
        // A login moved on another node re-lays out the machine groups from the last read (M.ORCH-T2947).
        expansion.LoginOrderChanged += (_, _) => Root.ApplyMeshSidebar();
        return expansion.Nodes;
    });

    /// <summary>The dashboard's expansion model, once the root's handlers for its changes are wired.</summary>
    private ExpansionModel SidebarExpansion
    {
        get
        {
            _ = MeshExpansion;
            return dashboard.Expansion;
        }
    }

    /// <summary>This machine's name in the mesh's keys; null outside a mesh.</summary>
    private string? MeshMachineHere => Root.meshMachineRead ?? MeshConfig.Load()?.Machine;

    /// <summary>Shows the shared row of the node <paramref name="machine"/>/<paramref name="login"/> (the machine's pane when no login).</summary>
    private void ApplyExpansion(string machine, string? login)
    {
        var self = Root;
        foreach (var pane in self.meshSidebarMachines.Where(m => m.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)))
            if (login is null) pane.RefreshExpanded();
            else foreach (var node in pane.Logins.Where(l => l.Login.Equals(login, StringComparison.OrdinalIgnoreCase))) node.RefreshExpanded();
        if (login is not null && MeshMachineHere is { } here && here.Equals(machine, StringComparison.OrdinalIgnoreCase))
            foreach (var tab in self.OrgTabs.Where(t => t.MeshLogin is { } email && (email.Equals(login, StringComparison.OrdinalIgnoreCase) || login.Length == 0 && t.tab.IsGlobal)))
                tab.ShowSharedExpanded();
    }

    /// <summary>Shows this login node's shared expanded state, kept under the login the mesh knows it by (<see cref="MeshLogin"/>,
    /// the global tab by its email, M.ORCH-T3555) as every other node's section of this machine reads it; with none chosen on any
    /// node yet, this node's own state is written there, so the other sections draw it as this tree does.</summary>
    private void ShowSharedExpanded()
    {
        if (MeshLogin is not { Length: > 0 } email || MeshMachineHere is not { } here) return;
        ShowExpanded(SidebarExpansion.ShowShared(here, email, Root.workspace?.GlobalEmail, isExpanded));
    }

    /// <summary>The person's own toggle of this login node: written to the shared UI state.</summary>
    private void ShareExpanded(bool open)
    {
        if (MeshLogin is { Length: > 0 } email && MeshMachineHere is { } here)
            SidebarExpansion.SetExpanded(new(here, email, open));
    }
}
