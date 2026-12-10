using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.UiHost.Handlers;

/// <summary>
/// <c>flow.report</c> (M.ORCH-T4697): ChatHost's gauges and totals into <see cref="ChatHostFlow"/>, answered with how long to wait
/// before the next report (<see cref="OrchestratorSettings.ChatHostFlowReportMs"/>). For the ChatHost only
/// (<see cref="CallerRoles.RequireChatHost"/>).
/// </summary>
internal sealed class FlowReportHandler(IHostCallContextAccessor calls, ChatHostFlow flow, Func<OrchestratorSettings> settings)
{
    public FlowReported Report(FlowReportParams parameters)
    {
        CallerRoles.RequireChatHost(calls);
        flow.Take(parameters);
        return new FlowReported(Math.Clamp(settings().ChatHostFlowReportMs, 250, 60000));
    }
}
