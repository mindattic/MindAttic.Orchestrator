using MindAttic.Orchestrator.Mesh;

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
        var expansion = new MeshNodeExpansion(MeshUi.Replica);
        expansion.Changed += (_, node) => OnUiThread(() => ApplyExpansion(node.Machine, node.Login));
        // A repo-family group toggled on another node re-reads that group in place; a login moved on another node re-lays out the
        // machine groups from the last read (M.ORCH-T2947).
        expansion.FamilyChanged += (_, group) => OnUiThread(() => ApplyFamilyExpansion(group.Machine, group.Login, group.Family));
        expansion.LoginOrderChanged += (_, _) => OnUiThread(() => Root.ApplyMeshSidebar());
        return expansion;
    });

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
            foreach (var tab in self.OrgTabs.Where(t => t.ScopeEmail is { } email && email.Equals(login, StringComparison.OrdinalIgnoreCase)))
                tab.ShowSharedExpanded();
    }

    /// <summary>Shows the shared row of repo family <paramref name="family"/> under <paramref name="machine"/>'s <paramref name="login"/>.</summary>
    private void ApplyFamilyExpansion(string machine, string login, string family)
    {
        foreach (var pane in Root.meshSidebarMachines.Where(m => m.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)))
            foreach (var node in pane.Logins.Where(l => l.Login.Equals(login, StringComparison.OrdinalIgnoreCase))) node.RefreshFamily(family);
        if (MeshMachineHere is { } here && here.Equals(machine, StringComparison.OrdinalIgnoreCase))
            foreach (var tab in Root.OrgTabs.Where(t => t.ScopeEmail is { } email && email.Equals(login, StringComparison.OrdinalIgnoreCase)))
                foreach (var group in tab.PaneFamilies.Where(f => f.Family.Equals(family, StringComparison.OrdinalIgnoreCase))) group.RefreshExpanded();
    }

    // ── This machine's own login node's panes in repo-family groups (M.ORCH-T3169) ──

    private IReadOnlyList<SidebarPaneFamily> paneFamilies = [];

    /// <summary>This login's panes cut into repo-family groups, each a collapsible header in the sidebar tree whose expanded state
    /// is shared by every mesh node (<c>sidebar/family/{machine}|{login}|{family}</c>); rebuilt as <see cref="Terminals"/> changes.</summary>
    public IReadOnlyList<SidebarPaneFamily> PaneFamilies => paneFamilies;

    /// <summary>The machine and login this node's family groups are keyed by; null outside a mesh or on a tab with no login.</summary>
    internal (string Machine, string Login)? FamilyScope =>
        ScopeEmail is { Length: > 0 } email && MeshMachineHere is { Length: > 0 } here ? (here, email) : null;

    private void RebuildPaneFamilies()
    {
        paneFamilies = SidebarPaneFamily.Cut(this, Terminals.Panes);
        Raise(nameof(PaneFamilies));
    }

    /// <summary>Shows this login node's shared expanded state, when one was chosen on any node.</summary>
    private void ShowSharedExpanded()
    {
        if (ScopeEmail is { } email && MeshMachineHere is { } here && MeshExpansion.Shared(here, email) is { } open) ShowExpanded(open);
    }

    /// <summary>The person's own toggle of this login node: written to the shared UI state.</summary>
    private void ShareExpanded(bool open)
    {
        if (ScopeEmail is { } email && MeshMachineHere is { } here) MeshExpansion.Set(here, email, open);
    }
}
