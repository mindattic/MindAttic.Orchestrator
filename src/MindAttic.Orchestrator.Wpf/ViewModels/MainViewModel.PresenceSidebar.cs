namespace MindAttic.Orchestrator.Wpf.ViewModels;

public sealed partial class MainViewModel
{
    // ── The other nodes' presence on the sidebar's rows (M.ORCH-T2962) ──
    // A login row shows every node that has one of its CLIs on screen; another machine's CLI rows get theirs as the sidebar is
    // built (MeshSidebar.Remotes' viewers), so a presence change rebuilds it.

    private IReadOnlyList<PresenceMark> loginViewers = [];

    /// <summary>Every other mesh node that has one of this login's CLIs on screen, one mark per node.</summary>
    public IReadOnlyList<PresenceMark> LoginViewers
    {
        get => loginViewers;
        private set
        {
            if (loginViewers.SequenceEqual(value)) return;
            loginViewers = value;
            Raise();
            Raise(nameof(HasLoginViewers));
        }
    }

    public bool HasLoginViewers => loginViewers.Count > 0;

    /// <summary>Gives each login row the marks of its CLIs' tabs, and rebuilds the other machines' panes with theirs.</summary>
    private void ShowSidebarPresence()
    {
        foreach (var tab in loginTabs)
            tab.LoginViewers = [.. tab.Terminals.Panes.SelectMany(p => p.Viewers).DistinctBy(v => v.Machine).OrderBy(v => v.Machine, StringComparer.OrdinalIgnoreCase)];
        ApplyMeshSidebar();
    }
}
