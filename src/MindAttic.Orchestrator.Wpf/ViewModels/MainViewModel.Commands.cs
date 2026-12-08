using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Plans;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// The window's actions run through Core's <see cref="DashboardCommands"/> (M.ORCH-T3691), by the same names a UiHost client calls:
/// the ones whose work still lives in the view models are handled here, a refusal is toasted, and what a command hands back for the
/// window to do (<see cref="HostInstruction"/>) is carried out here.
/// </summary>
public sealed partial class MainViewModel
{
    private bool commandsHandled;

    /// <summary>The dashboard's commands, with this window's own handlers attached on first use.</summary>
    private DashboardCommands Commands
    {
        get
        {
            var commands = dashboard.Commands;
            if (Root.commandsHandled) return commands;
            Root.commandsHandled = true;
            commands.Handle<Ui.Dashboard.Plans.TogglePlansCommand, bool>(Ui.Dashboard.Plans.TogglePlansCommand.Name, _ => Root.IsPlansOpen = !Root.IsPlansOpen);
            commands.Handle<Ui.Dashboard.Plans.ClosePlansCommand, bool>(Ui.Dashboard.Plans.ClosePlansCommand.Name, _ => Root.IsPlansOpen = false);
            commands.Handle<Ui.Dashboard.Notices.InboxAct, Ui.Dashboard.Notices.InboxActed>(Ui.Dashboard.Notices.NoticesContract.InboxAct, (p, _) => Root.Shown.ActInboxAsync(p));
            Root.HandleHostCommands(commands);
            Root.HandleWorkCommands(commands);
            return commands;
        }
    }

    /// <summary>Runs command <paramref name="name"/> with <paramref name="parameters"/> for a click: a refusal is toasted, a host
    /// instruction carried out, a failure logged. Never throws.</summary>
    internal async void RunCommand(string name, object? parameters = null)
    {
        try
        {
            var outcome = await Commands.InvokeAsync(name, parameters);
            if (!outcome.Ok) Toasts.Insert(0, new ToastViewModel("Couldn't do that", string.Join(" ", outcome.Problems), Palette.Over, null));
            else if (outcome.Result is HostInstruction instruction) CarryOut(instruction);
        }
        catch (Exception ex)
        {
            OrchestratorLog.For("Dashboard").Error(ex, "{Command:l} failed; contained", name);
        }
    }

    private void CarryOut(HostInstruction instruction)
    {
        switch (instruction.Kind)
        {
            case HostInstruction.OpenFile: PlansModel.Shell(instruction.Target, Opener.Open); break;
            case HostInstruction.RevealFile: PlansModel.Shell(instruction.Target, Opener.Reveal); break;
            case HostInstruction.OpenTicket: OpenInTickets(instruction.Target); break;
            case HostInstruction.OpenTicketsApp: OpenTicketsApp(); break;
            case HostInstruction.OpenRoadmap: OpenRoadmap(); break;
            case HostInstruction.ShowCommitProjects or HostInstruction.ShowCommitAll: Root.WindowInstruction?.Invoke(instruction); break;
            default: OrchestratorLog.For("Dashboard").Warning("No way to carry out {Kind:l} here", instruction.Kind); break;
        }
    }
}
