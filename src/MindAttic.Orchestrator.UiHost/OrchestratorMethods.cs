using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// UiHost's <see cref="IOrchestratorMethods"/> (M.ORCH-T3789). Only <c>host.info</c> is served so far (by
/// <see cref="HostInfoService"/>); every command answers <see cref="NotImplementedHereCode"/> until M.ORCH-T3645 maps them to
/// DashboardCommands.
/// </summary>
internal sealed class OrchestratorMethods : IOrchestratorMethods
{
    /// <summary>The wire error a contract method this host doesn't carry out yet answers (apps use 2000 up).</summary>
    public const int NotImplementedHereCode = 2000;

    public Task<HostInstruction> CmdTicketsOpenAsync(CmdTicketsOpenParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdTicketsOpen);

    public Task<HostInstruction> CmdTicketsAppAsync(CmdTicketsAppParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdTicketsApp);

    public Task<HostInstruction> CmdRoadmapShowAsync(CmdRoadmapShowParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdRoadmapShow);

    public Task<bool> CmdPlansToggleAsync(CmdPlansToggleParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdPlansToggle);

    public Task<bool> CmdPlansCloseAsync(CmdPlansCloseParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdPlansClose);

    public Task<HostInstruction> CmdPlansOpenAsync(CmdPlansOpenParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdPlansOpen);

    public Task<HostInstruction> CmdPlansRevealAsync(CmdPlansRevealParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdPlansReveal);

    public Task<bool> CmdSidebarSetExpandedAsync(CmdSidebarSetExpandedParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdSidebarSetExpanded);

    public Task<bool> CmdPromptsReorderAsync(CmdPromptsReorderParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdPromptsReorder);

    public Task<bool> CmdPromptsRemoveAsync(CmdPromptsRemoveParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdPromptsRemove);

    public Task<bool> CmdPromptsDeliverNowAsync(CmdPromptsDeliverNowParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdPromptsDeliverNow);

    public Task<bool> CmdNoticesDismissAsync(CmdNoticesDismissParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdNoticesDismiss);

    public Task<bool> CmdNotificationsMarkReadAsync(CmdNotificationsMarkReadParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdNotificationsMarkRead);

    public Task<InboxActResult> CmdInboxActAsync(CmdInboxActParams parameters, CancellationToken cancellationToken) => NotHere<InboxActResult>(OrchestratorMethodNames.CmdInboxAct);

    public Task<bool> CmdSessionsQuicksaveShownAsync(CmdSessionsQuicksaveShownParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdSessionsQuicksaveShown);

    public Task<bool> CmdSessionsQuickSaveAllAsync(CmdSessionsQuickSaveAllParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdSessionsQuickSaveAll);

    public Task<bool> CmdSessionsQuickLoadAllAsync(CmdSessionsQuickLoadAllParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdSessionsQuickLoadAll);

    public Task<HostInstruction> CmdReportUsageAsync(CmdReportUsageParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdReportUsage);

    public Task<bool> CmdUsersAddLoginAsync(CmdUsersAddLoginParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdUsersAddLogin);

    public Task<bool> CmdUsersSignInAsync(CmdUsersSignInParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdUsersSignIn);

    public Task<bool> CmdUsersSignOutAsync(CmdUsersSignOutParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdUsersSignOut);

    public Task<bool> CmdUsersRenameAsync(CmdUsersRenameParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdUsersRename);

    public Task<bool> CmdOrgsLimitAsync(CmdOrgsLimitParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdOrgsLimit);

    public Task<bool> CmdOrgsSwitchAsync(CmdOrgsSwitchParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdOrgsSwitch);

    public Task<bool> CmdBillingSetAsync(CmdBillingSetParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdBillingSet);

    public Task<bool> CmdCliNewAsync(CmdCliNewParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdCliNew);

    public Task<bool> CmdTabCloseAsync(CmdTabCloseParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdTabClose);

    public Task<bool> CmdTabRenameAsync(CmdTabRenameParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdTabRename);

    public Task<bool> CmdTabMoveAsync(CmdTabMoveParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdTabMove);

    public Task<bool> CmdDaemonRestartAsync(CmdDaemonRestartParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdDaemonRestart);

    public Task<bool> CmdProjectOpenAsync(CmdProjectOpenParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdProjectOpen);

    public Task<bool> CmdProjectsRefreshAsync(CmdProjectsRefreshParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdProjectsRefresh);

    public Task<HostInstruction> CmdCommitStartAsync(CmdCommitStartParams parameters, CancellationToken cancellationToken) => NotHere<HostInstruction>(OrchestratorMethodNames.CmdCommitStart);

    public Task<bool> CmdLoginSetColourAsync(CmdLoginSetColourParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdLoginSetColour);

    public Task<bool> CmdSettingsSetAsync(CmdSettingsSetParams parameters, CancellationToken cancellationToken) => NotHere<bool>(OrchestratorMethodNames.CmdSettingsSet);

    private static Task<T> NotHere<T>(string method) =>
        Task.FromException<T>(new HostMethodException(NotImplementedHereCode, $"{method} is not implemented here yet.", new { method }));
}
