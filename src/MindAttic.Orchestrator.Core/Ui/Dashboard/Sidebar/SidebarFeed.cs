using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;

namespace MindAttic.Orchestrator.Ui.Dashboard.Sidebar;

/// <summary>
/// The sidebar built in Core (M.ORCH-T4021), so UiHost publishes it with no WPF: this machine's section from the shown org's logins
/// (their cards from <see cref="DashboardModel.Logins"/>, in its order, and their CLI tabs from <see cref="DashboardModel.Tabs"/>),
/// rebuilt whenever either changes; UiHost runs one over its model. This machine is keyed by its mesh machine, else its own name.
/// </summary>
public sealed class SidebarFeed(DashboardModel model) : IDisposable
{
    private readonly Lazy<(string Machine, string Name)> here = new(() =>
    {
        var name = MeshMembers.HereDisplayName();
        return (MeshConfig.Load()?.Machine ?? name, name);
    });
    private int started;

    /// <summary>Builds the sidebar now and again on every change to the login cards or the CLI tabs.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 1) return;
        model.Logins.Changed += OnLoginsChanged;
        model.Tabs.Changed += Build;
        Build();
    }

    private void OnLoginsChanged(object? sender, EventArgs e) => Build();

    /// <summary>Puts this machine's section into <see cref="DashboardModel.Sidebar"/> from the cards and tabs as they are now.</summary>
    public void Build()
    {
        try
        {
            var (machine, name) = here.Value;
            var orgs = model.Orgs;
            var cards = model.Logins.Logins
                .Where(c => (ApiKeyPerson.Is(c.Email) ? Organization.DefaultId : orgs.Directory.OrgOfClaude(c.Email)) == orgs.SelectedId)
                .ToList();
            var slice = model.Tabs.Slice();
            var tabs = new TabsSlice([.. cards.Select(c => slice.Logins.FirstOrDefault(l => l.Login.Equals(c.Email, StringComparison.OrdinalIgnoreCase))
                ?? new LoginTabs(c.Email, []))], slice.PendingMoves);
            lock (model.Sidebar) model.Sidebar.Update(SidebarModel.Here(machine, name, null, tabs, cards), []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The sidebar couldn't be built");
        }
    }

    /// <summary>Stops following the cards and tabs.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref started, 2) != 1) return;
        model.Logins.Changed -= OnLoginsChanged;
        model.Tabs.Changed -= Build;
    }
}
