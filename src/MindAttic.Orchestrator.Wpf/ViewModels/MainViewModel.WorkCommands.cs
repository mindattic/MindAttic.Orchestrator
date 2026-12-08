using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The tab, CLI and project commands (M.ORCH-T3783) this window runs itself: each finds its login's tab by email and its CLI tab by
/// its tabs-slice id (<see cref="TabEntryOf"/>), then does what the menu item or button did before.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>A command's instruction only the window itself can carry out (a commit window), raised on the global login's tab.</summary>
    internal event Action<HostInstruction>? WindowInstruction;

    /// <summary>This tab's login as commands name it: its email, the global login's for the global tab.</summary>
    internal string? CommandLogin => ScopeEmail ?? Root.workspace?.GlobalEmail;

    private void HandleWorkCommands(DashboardCommands commands)
    {
        commands.Handle<NewCliCommand, bool>(NewCliCommand.Name, async (p, ct) =>
        {
            if (p.Machine is { } machine) return (await StartOnPeerAsync(machine, p.Login, p.Repo, p.Prompt)).ExitCode == 0;
            if (LoginTab(p.Login) is not { } tab || Project(p.Repo) is not { } project) return false;
            SelectedTab = tab;
            _ = tab.OpenProjectAsync(project, OpenProjectWindow.ProviderKey);
            return true;
        });
        commands.Handle<OpenProjectCommand, bool>(OpenProjectCommand.Name, p =>
        {
            if (LoginTab(p.Login) is not { } tab) return false;
            if (p.Repo is null)
            {
                SelectedTab = tab;
                _ = tab.OpenGeneralPromptAsync(p.Kind);
                return true;
            }
            if (Project(p.Repo) is not { } project) return false;
            SelectedTab = tab;
            _ = tab.OpenProjectAsync(project, p.Kind);
            return true;
        });
        commands.Handle<CloseTabCommand, bool>(CloseTabCommand.Name, p => Pane(p.TabId) is { } pane && AllTerminals.CloseAsked(pane));
        commands.Handle<RenameTabCommand, bool>(RenameTabCommand.Name, p => Pane(p.TabId) is { } pane && AllTerminals.Rename(pane, p.Title));
        commands.Handle<MoveTabCommand, bool>(MoveTabCommand.Name, async (p, ct) =>
        {
            if (Pane(p.TabId) is not { } pane || loginTabs.FirstOrDefault(t => t.Terminals.Panes.Contains(pane)) is not { } from
                || pane.HostPid is not { } host || from.AgentOfHost(host) is not { } agent) return false;
            var targets = await from.MoveTargetsAsync(agent.OwnLogin);
            if (targets.FirstOrDefault(t => string.Equals(t.IsGlobal ? CommandLogin : t.Email, p.ToLogin, StringComparison.OrdinalIgnoreCase)) is not { } target)
                return false;
            await from.MoveToAccountAsync(agent.Repo, agent.SessionId, agent.CliPid, target);
            return true;
        });
        commands.Handle<RefreshProjectsCommand, bool>(RefreshProjectsCommand.Name, async (p, ct) =>
        {
            if ((p.Login is null ? Shown : LoginTab(p.Login)) is not { } tab) return false;
            await tab.RefreshProjectListAsync();
            return true;
        });
        commands.Handle<SetLoginColourCommand, bool>(SetLoginColourCommand.Name, async (p, ct) =>
        {
            if (LoginTab(p.Login) is not { } tab) return false;
            await tab.ChangeTabColorAsync(p.Colour);
            return true;
        });
    }

    internal MainViewModel? LoginTab(string login) =>
        loginTabs.FirstOrDefault(t => string.Equals(t.CommandLogin, login, StringComparison.OrdinalIgnoreCase));

    private static RosterProject? Project(string repo) =>
        ProjectTree is { } tree ? Leaves(tree).FirstOrDefault(p => string.Equals(p.Name, repo, StringComparison.OrdinalIgnoreCase)) : null;

    private TerminalPaneViewModel? Pane(string tabId) =>
        AllTerminals.Panes.FirstOrDefault(p => string.Equals(TabEntryOf(p).Id, tabId, StringComparison.OrdinalIgnoreCase));
}
