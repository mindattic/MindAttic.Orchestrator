using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Work;

/// <summary>
/// panel/agents (M.ORCH-T4496), as Electron's work\AgentsPanel.tsx over the agents slice: "3 agents, 1 running" over every
/// login, then each login with agents under its name, each agent's state (good while it runs), role, line and heartbeat, its
/// tip on hover, in the order Core gives them.
/// </summary>
public partial class AgentsPanel : UserControl, IDisposable
{
    private readonly SliceViewModel<AgentsSlice> _agents;

    public AgentsPanel()
    {
        InitializeComponent();
        _agents = new SliceViewModel<AgentsSlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.Agents, Dispatcher);
        _agents.PropertyChanged += (_, _) => Show();
    }

    /// <summary>"3 agents, 1 running" over every login, as work.ts's agentsSummary.</summary>
    public static string AgentsSummary(AgentsSlice slice)
    {
        var all = slice.Logins.SelectMany(entry => entry.Agents).ToList();
        var running = all.Count(agent => agent.IsRunning);
        return $"{all.Count:N0} agent{(all.Count == 1 ? "" : "s")}, {running:N0} running";
    }

    public void Dispose() => _agents.Dispose();

    private void Show()
    {
        if (_agents.Value is not { } slice) return;
        Connecting.Visibility = Visibility.Collapsed;
        var logins = slice.Logins.Where(entry => entry.Agents.Count > 0).ToList();
        NoAgents.Visibility = logins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Scroller.Visibility = logins.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Summary.Text = AgentsSummary(slice);
        Groups.Children.Clear();
        foreach (var entry in logins)
        {
            var group = new StackPanel();
            AutomationProperties.SetName(group, entry.Login);
            group.Children.Add(WorkRow.Heading(entry.Login));
            foreach (var agent in entry.Agents) group.Children.Add(Row(agent));
            Groups.Children.Add(group);
        }
    }

    private static FrameworkElement Row(AgentEntry agent)
    {
        var row = WorkRow.Create(
            WorkRow.Badge(agent.State, agent.IsRunning ? "good" : "neutral"),
            WorkRow.Repo(agent.Role),
            WorkRow.Line(agent.Line),
            WorkRow.Note(agent.Heartbeat));
        row.ToolTip = string.IsNullOrEmpty(agent.Tip) ? null : agent.Tip;
        AutomationProperties.SetAutomationId(row, "AgentRow");
        return row;
    }
}
