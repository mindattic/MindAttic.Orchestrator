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
        var now = settings();
        // The park time rides on the answer (M.ORCH-T4871), so ChatHost parks idle chats on the one ParkIdleCliMinutes setting.
        return new FlowReported(Math.Clamp(now.ChatHostFlowReportMs, 250, 60000), now.ParkIdleCliMinutes);
    }
}
