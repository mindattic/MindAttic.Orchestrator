using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>A CLI tab's Undock: its tab goes, its CLI runs on headless (M.ORCH-T4870).</summary>
public sealed record UndockTabCommand(string TabId)
{
    public const string Name = "cmd.tab.undock";
}

/// <summary>Dock: an undocked CLI's tab comes back (M.ORCH-T4870).</summary>
public sealed record DockTabCommand(string TabId)
{
    public const string Name = "cmd.tab.dock";
}

/// <summary>Asks for this machine's undocked CLIs, for the tab menu's Dock sessions (M.ORCH-T4870).</summary>
public sealed record UndockedTabsCommand
{
    public const string Name = "cmd.tab.undocked";
}

/// <summary>
/// Undock and Dock sessions in the new frontends, as WPF's tab menu and <c>orchestrator undock</c>/<c>dock</c> (M.ORCH-T1448) do
/// them (M.ORCH-T4870): undocking marks the session's pane file <see cref="PaneRequest.Undocked"/>, which
/// <see cref="Tabs.TabsFeed.Reader"/> leaves out, and tells any WPF dashboard over the term bus; docking clears the mark and
/// re-announces the session as started. Neither touches the CLI or its TermHost.
/// </summary>
public static class TabDock
{
    internal static void Add(DashboardCommands commands)
    {
        commands.Handle<UndockTabCommand, bool>(UndockTabCommand.Name, p => Set(p.TabId, undocked: true));
        commands.Handle<DockTabCommand, bool>(DockTabCommand.Name, p => Set(p.TabId, undocked: false));
        commands.Handle<UndockedTabsCommand, IReadOnlyList<UndockedTab>>(UndockedTabsCommand.Name, _ => Undocked());
    }

    /// <summary>Marks running session <paramref name="tabId"/> undocked or docked and says so on the term bus; false for no such
    /// session or a pane file that couldn't be written.</summary>
    public static bool Set(string tabId, bool undocked)
    {
        if (TermSessions.Enumerate().FirstOrDefault(s => string.Equals(s.Id, tabId, StringComparison.OrdinalIgnoreCase)) is not { } session)
            return false;
        if (!TermPaneFile.SetUndocked(session, undocked)) return false;
        TermBus.TrySend(new TermSessionEvent(session, undocked ? TermSessionEvents.Undock : TermSessionEvents.Started));
        return true;
    }

    /// <summary>This machine's running, undocked sessions, oldest first.</summary>
    public static IReadOnlyList<UndockedTab> Undocked() =>
        [.. TermSessions.Enumerate()
            .Where(s => !s.Exited && TermPaneFile.Read(s.Id)?.Undocked == true)
            .OrderBy(s => s.StartedUtc)
            .Select(s => new UndockedTab(s.Id, !string.IsNullOrWhiteSpace(s.Repo) ? s.Repo! : s.Title ?? s.Id))];
}
