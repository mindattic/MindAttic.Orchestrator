using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The sidebar's machines > logins > CLIs tree put into the dashboard model's <see cref="SidebarModel"/> (M.ORCH-T4015), so the
/// sidebar slice carries what the sidebar draws: this machine's pane from the shown org's login tabs in their order (their CLI tabs
/// from the tabs slice, their cards from the logins slice) and every other machine as the last mesh read lays it out. It follows
/// each mesh read, each change to the login cards and each change to the tab strip.
/// </summary>
public sealed partial class MainViewModel
{
    private bool sidebarMirrorWatched;
    private int sidebarMirrorQueued;

    /// <summary>One sidebar mirror on the UI thread, however many changes asked for it.</summary>
    private void QueueSidebarMirror()
    {
        if (Interlocked.Exchange(ref sidebarMirrorQueued, 1) == 1) return;
        OnUiThread(() =>
        {
            Interlocked.Exchange(ref sidebarMirrorQueued, 0);
            MirrorSidebar();
        });
    }

    /// <summary>Puts this machine's pane and every other machine's into <see cref="DashboardModel.Sidebar"/>.</summary>
    private void MirrorSidebar()
    {
        if (!IsGlobalTab) { Root.MirrorSidebar(); return; }
        if (!sidebarMirrorWatched)
        {
            sidebarMirrorWatched = true;
            dashboard.Logins.Changed += (_, _) => QueueSidebarMirror();
            dashboard.Tabs.Changed += QueueSidebarMirror;
        }
        var global = workspace?.GlobalEmail ?? "";
        var shown = OrgTabs.Select(t => t.ScopeEmail ?? global).ToList();
        var slice = dashboard.Tabs.Slice();
        var tabs = new TabsSlice([.. shown.Select(email => slice.Logins.FirstOrDefault(l => l.Login.Equals(email, StringComparison.OrdinalIgnoreCase))
            ?? new LoginTabs(email, []))], slice.PendingMoves);
        var cards = dashboard.Logins.Logins.Where(c => shown.Contains(c.Email, StringComparer.OrdinalIgnoreCase)).ToList();
        var here = SidebarModel.Here(meshMachineRead ?? hereName.Value, hereName.Value, hereColour, tabs, cards, MeshExpansion);
        var read = meshSidebarRead;
        if (read is null)
        {
            dashboard.Sidebar.Update(here, []);
            return;
        }
        var mirror = MeshSidebar.Mirror(read.ReadUtc, DateTime.UtcNow, read.MirrorStaleSeconds);
        var machines = SidebarModel.Read(new SidebarRead(meshMachineRead, hereName.Value, read.Members, read.Rows, read.Peers, read.Sources,
            read.DisplayNames, read.SelfLate, read.NodeColours), TitleOf, MeshExpansion);
        dashboard.Sidebar.Update(here, [.. machines.Select(m => SidebarModel.Remote(m, TitleOf, MeshExpansion, meshSaid, mirror))]);

        string? TitleOf(string login) => OrgTabFor(login)?.TabFaceTitle;
    }
}
