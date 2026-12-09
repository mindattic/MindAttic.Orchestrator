using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;
using MindAttic.Orchestrator.WpfShell.Work;

namespace MindAttic.Orchestrator.WpfShell.Dashboard;

/// <summary>
/// panel/dashboard (M.ORCH-T4504), as Electron's dashboard\DashboardWindow.tsx and dashboardTabs.ts: "Dashboard" with how many
/// repos there are, how many work and how many tickets stand open, over the tabs Repos (the tiles and the queue, labelled with
/// the queue's length), Assigned work (with every login's assigned count), Agents and Audit (with the last run's findings).
/// </summary>
public partial class DashboardPanel : UserControl, IDisposable
{
    private readonly SliceViewModel<ReposSlice> _repos;
    private readonly SliceViewModel<AssignedSlice> _assigned;
    private readonly SliceViewModel<AuditSlice> _audit;

    public DashboardPanel()
    {
        InitializeComponent();
        ReposTab.Content = new RepoTiles();
        AssignedTab.Content = new AssignedPanel();
        AgentsTab.Content = new AgentsPanel();
        AuditTab.Content = new AuditPanel();
        Tabs.SelectedIndex = 0;
        var client = ((App)Application.Current).Host.Client;
        _repos = new SliceViewModel<ReposSlice>(client, OrchestratorStatePaths.Repos, Dispatcher);
        _assigned = new SliceViewModel<AssignedSlice>(client, OrchestratorStatePaths.Assigned, Dispatcher);
        _audit = new SliceViewModel<AuditSlice>(client, OrchestratorStatePaths.Audit, Dispatcher);
        _repos.PropertyChanged += (_, _) => Show();
        _assigned.PropertyChanged += (_, _) => Show();
        _audit.PropertyChanged += (_, _) => Show();
    }

    /// <summary>"Repos (3)": the label with its count, the label alone at none or before the slice comes.</summary>
    public static string Counted(string label, int? count) => count is > 0 ? WorkRow.Label(label, count.Value) : label;

    /// <summary>"40 repos · 2 working · 310 open", as dashboardTabs.ts's dashboardHeadline.</summary>
    public static string DashboardHeadline(ReposSlice? repos)
    {
        if (repos is null) return "Connecting to the backend...";
        var working = repos.Repos.Count(repo => repo.State == RepoState.Working);
        var open = repos.Repos.Sum(repo => repo.OpenTickets);
        return string.Join(" · ", new[]
        {
            $"{repos.Repos.Count:N0} repos",
            working > 0 ? $"{working:N0} working" : "",
            RepoTiles.OpenText(open),
        }.Where(part => part.Length > 0));
    }

    public void Dispose()
    {
        _repos.Dispose();
        _assigned.Dispose();
        _audit.Dispose();
        foreach (var tab in Tabs.Items.OfType<TabItem>()) (tab.Content as IDisposable)?.Dispose();
    }

    private void Show()
    {
        Headline.Text = DashboardHeadline(_repos.Value);
        ReposTab.Header = Counted("Repos", _repos.Value?.Queue.Count);
        AssignedTab.Header = Counted("Assigned work", _assigned.Value?.Logins.Sum(login => login.Assigned.Count));
        AuditTab.Header = Counted("Audit", _audit.Value is null ? null : AuditPanel.AuditFindings(_audit.Value));
    }
}

/// <summary>Registers the Dashboard panel under its name in OrchestratorPanels.</summary>
public sealed class DashboardModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Panel("dashboard", () => new DashboardPanel());
}
