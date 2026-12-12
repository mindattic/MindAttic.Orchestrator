using System.Globalization;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>Asks for CLI tab <paramref name="TabId"/>'s process ids (M.ORCH-T4869).</summary>
public sealed record CliPidsCommand(string TabId)
{
    public const string Name = "cmd.cli.pids";
}

/// <summary>The CLI tab menu's Copy PID and Copy host PID (WPF <c>AddCopyPidItems</c>, M.ORCH-T4869).</summary>
public static class CliPids
{
    internal static void Add(DashboardCommands commands, DashboardModel model) =>
        commands.Handle<CliPidsCommand, CliPidsResult>(CliPidsCommand.Name, p => Of(model, p.TabId));

    /// <summary>Tab <paramref name="tabId"/>'s pids, each null when it isn't known (a chat, another machine's tab, a CLI whose first
    /// turn hasn't started): its TermHost's from the running sessions, its CLI's from the live CLI roster
    /// found by that host's pid, as Open as chat finds it.</summary>
    public static CliPidsResult Of(DashboardModel model, string tabId)
    {
        if (model.Tabs.Get(tabId) is not { Node: null } || TermSessions.Get(tabId) is not { HostPid: > 0 } running) return new(null, null);
        var move = AccountMove.Default(store: model.Store);
        var found = AccountMove.Find(move.Live(new HostSessionScanner(model.Aggregator.Options).Scan(), DateTime.UtcNow),
            running.HostPid.ToString(CultureInfo.InvariantCulture));
        return new(found.Count == 1 ? found[0].Pid : null, running.HostPid);
    }
}
