using System.Text.Json;
using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Contract;
using MindAttic.SideBar.Ui.Dashboard;
using MindAttic.SideBar.UiHost.Handlers;
using HostInstruction = MindAttic.SideBar.Ui.Contract.HostInstruction;

namespace MindAttic.SideBar.UiHost;

/// <summary>
/// UiHost's <see cref="IOrchestratorMethods"/> (M.ORCH-T3789, M.ORCH-T3645): each <c>cmd.*</c> method runs the same-named command
/// on the hosted <see cref="DashboardModel.Commands"/>, its params handed over as their JSON and its result (a bool, a
/// <see cref="HostInstruction"/> for Electron main to carry out, an <see cref="InboxActResult"/>) handed back as the contract's
/// record. A command only the WPF host runs answers <see cref="NotAvailableHereCode"/>, a refusal <see cref="RefusedCode"/> with
/// Core's problems, and a name Core doesn't declare <see cref="UnknownCommandCode"/> (protocol.md section 3).
/// <c>chat.launchEnv</c> is <see cref="ChatLaunchHandler"/>'s, on the registered <see cref="ClaudeLaunchEnv"/> or the real one.
/// <c>flow.report</c> is <see cref="FlowReportHandler"/>'s, on the registered <see cref="ChatHostFlow"/> or one in this process's registry.
/// </summary>
internal sealed class OrchestratorMethods(DashboardModel model, IHostCallContextAccessor calls, ClaudeLaunchEnv? launchEnv = null, ChatHostFlow? chatHostFlow = null, JsonStore? store = null) : IOrchestratorMethods
{
    /// <summary>The command is declared in Core but only the WPF host runs it so far; <c>data: { method }</c>.</summary>
    public const int NotAvailableHereCode = 2000;

    /// <summary>Core refused the command (params of another shape, or its check found them wrong); the message is Core's problems
    /// in plain English, <c>data: { method, problems }</c>.</summary>
    public const int RefusedCode = 2001;

    /// <summary>The contract names a command Core doesn't declare; <c>data: { method }</c>.</summary>
    public const int UnknownCommandCode = 2002;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // A remote caller (M.ORCH-T4761) is refused any method off CallerRoles.RemoteAllowed before the method runs.
    private readonly bool remoteChecked = RefuseRemoteCaller(calls);

    private static bool RefuseRemoteCaller(IHostCallContextAccessor calls)
    {
        CallerRoles.RefuseRemote(calls);
        return true;
    }

    private readonly ChatLaunchHandler chatLaunch = new(calls, launchEnv ?? ClaudeLaunchEnv.Default);

    private readonly FlowReportHandler flowReport = new(calls, chatHostFlow ?? new ChatHostFlow(FlowRegistry.Process, HostInfoService.LocalNodeId() is { Length: > 0 } id ? id : Environment.MachineName),
        () => store?.TryLoadSettings(out var settings) == true ? settings : new OrchestratorSettings());

    public Task<HostInstruction> CmdTicketsOpenAsync(CmdTicketsOpenParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdTicketsOpen, parameters, cancellationToken);

    public Task<HostInstruction> CmdTicketsAppAsync(CmdTicketsAppParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdTicketsApp, parameters, cancellationToken);

    public Task<HostInstruction> CmdRoadmapShowAsync(CmdRoadmapShowParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdRoadmapShow, parameters, cancellationToken);

    public Task<bool> CmdTicketsExpandAsync(CmdTicketsExpandParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTicketsExpand, parameters, cancellationToken);

    public Task<bool> CmdTicketsCollapseAsync(CmdTicketsCollapseParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTicketsCollapse, parameters, cancellationToken);

    public Task<TicketReveal?> CmdTicketsRevealAsync(CmdTicketsRevealParams parameters, CancellationToken cancellationToken) => RunAsync<TicketReveal?>(OrchestratorMethodNames.CmdTicketsReveal, parameters, cancellationToken, nullable: true);

    public Task<bool> CmdPlansToggleAsync(CmdPlansToggleParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPlansToggle, parameters, cancellationToken);

    public Task<bool> CmdPlansCloseAsync(CmdPlansCloseParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPlansClose, parameters, cancellationToken);

    public Task<HostInstruction> CmdPlansOpenAsync(CmdPlansOpenParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdPlansOpen, parameters, cancellationToken);

    public Task<HostInstruction> CmdPlansRevealAsync(CmdPlansRevealParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdPlansReveal, parameters, cancellationToken);

    public Task<bool> CmdSidebarSetExpandedAsync(CmdSidebarSetExpandedParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSidebarSetExpanded, parameters, cancellationToken);

    public Task<bool> CmdPromptsReorderAsync(CmdPromptsReorderParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPromptsReorder, parameters, cancellationToken);

    public Task<bool> CmdPromptsRemoveAsync(CmdPromptsRemoveParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPromptsRemove, parameters, cancellationToken);

    public Task<bool> CmdPromptsEditAsync(CmdPromptsEditParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPromptsEdit, parameters, cancellationToken);

    public Task<bool> CmdPromptsDeliverNowAsync(CmdPromptsDeliverNowParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPromptsDeliverNow, parameters, cancellationToken);

    public Task<string?> CmdPromptsImageAsync(CmdPromptsImageParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdPromptsImage, parameters, cancellationToken, nullable: true);

    public Task<PromptQueueResult> CmdPromptsQueueAsync(CmdPromptsQueueParams parameters, CancellationToken cancellationToken) => RunAsync<PromptQueueResult>(OrchestratorMethodNames.CmdPromptsQueue, parameters, cancellationToken);

    public Task<bool> CmdNoticesDismissAsync(CmdNoticesDismissParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdNoticesDismiss, parameters, cancellationToken);

    public Task<bool> CmdNotificationsMarkReadAsync(CmdNotificationsMarkReadParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdNotificationsMarkRead, parameters, cancellationToken);

    public Task<InboxActResult> CmdInboxActAsync(CmdInboxActParams parameters, CancellationToken cancellationToken) => RunAsync<InboxActResult>(OrchestratorMethodNames.CmdInboxAct, parameters, cancellationToken);

    public Task<QueueActResult> CmdQueueStartAsync(CmdQueueStartParams parameters, CancellationToken cancellationToken) => RunAsync<QueueActResult>(OrchestratorMethodNames.CmdQueueStart, parameters, cancellationToken);

    public Task<QueueActResult> CmdQueueReleaseAsync(CmdQueueReleaseParams parameters, CancellationToken cancellationToken) => RunAsync<QueueActResult>(OrchestratorMethodNames.CmdQueueRelease, parameters, cancellationToken);

    public Task<bool> CmdSessionsQuicksaveShownAsync(CmdSessionsQuicksaveShownParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSessionsQuicksaveShown, parameters, cancellationToken);

    public Task<bool> CmdSessionsQuickSaveAllAsync(CmdSessionsQuickSaveAllParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSessionsQuickSaveAll, parameters, cancellationToken);

    public Task<bool> CmdSessionsQuickLoadAllAsync(CmdSessionsQuickLoadAllParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSessionsQuickLoadAll, parameters, cancellationToken);

    public Task<IReadOnlyList<QuicksaveHandoff>> CmdSessionsQuicksavesAsync(CmdSessionsQuicksavesParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<QuicksaveHandoff>>(OrchestratorMethodNames.CmdSessionsQuicksaves, parameters, cancellationToken);
    public Task<bool> CmdSessionsDeleteQuicksaveAsync(CmdSessionsDeleteQuicksaveParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSessionsDeleteQuicksave, parameters, cancellationToken);
    public Task<bool> CmdSessionsPageAsync(CmdSessionsPageParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSessionsPage, parameters, cancellationToken);

    public Task<HostInstruction> CmdReportUsageAsync(CmdReportUsageParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdReportUsage, parameters, cancellationToken);

    public Task<bool> CmdUsersAddLoginAsync(CmdUsersAddLoginParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersAddLogin, parameters, cancellationToken);

    public Task<bool> CmdUsersSignInAsync(CmdUsersSignInParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersSignIn, parameters, cancellationToken);

    public Task<bool> CmdUsersSignOutAsync(CmdUsersSignOutParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersSignOut, parameters, cancellationToken);

    public Task<bool> CmdUsersRenameAsync(CmdUsersRenameParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersRename, parameters, cancellationToken);

    public Task<bool> CmdUsersLockAsync(CmdUsersLockParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersLock, parameters, cancellationToken);

    public Task<bool> CmdUsersDeleteAsync(CmdUsersDeleteParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersDelete, parameters, cancellationToken);

    public Task<bool> CmdUsersSaveCredentialAsync(CmdUsersSaveCredentialParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersSaveCredential, parameters, cancellationToken);

    public Task<bool> CmdUsersDeleteCredentialAsync(CmdUsersDeleteCredentialParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUsersDeleteCredential, parameters, cancellationToken);

    public Task<bool> CmdOrgsLimitAsync(CmdOrgsLimitParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdOrgsLimit, parameters, cancellationToken);

    public Task<bool> CmdOrgsAllowAsync(CmdOrgsAllowParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdOrgsAllow, parameters, cancellationToken);

    public Task<bool> CmdOrgsDisallowAsync(CmdOrgsDisallowParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdOrgsDisallow, parameters, cancellationToken);

    public Task<bool> CmdOrgsUsageCreditsAsync(CmdOrgsUsageCreditsParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdOrgsUsageCredits, parameters, cancellationToken);

    public Task<bool> CmdOrgsSwitchAsync(CmdOrgsSwitchParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdOrgsSwitch, parameters, cancellationToken);

    public Task<bool> CmdBillingSetAsync(CmdBillingSetParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdBillingSet, parameters, cancellationToken);

    public Task<bool> CmdMeshStartOnPeerAsync(CmdMeshStartOnPeerParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdMeshStartOnPeer, parameters, cancellationToken);

    public Task<bool> CmdMeshStopOnPeerAsync(CmdMeshStopOnPeerParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdMeshStopOnPeer, parameters, cancellationToken);

    public Task<bool> CmdMeshOpenPeerTabAsync(CmdMeshOpenPeerTabParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdMeshOpenPeerTab, parameters, cancellationToken);

    public Task<MeshInviteResult> CmdMeshInviteAsync(CmdMeshInviteParams parameters, CancellationToken cancellationToken) => RunAsync<MeshInviteResult>(OrchestratorMethodNames.CmdMeshInvite, parameters, cancellationToken);

    public Task<MeshJoinAnswer> CmdMeshApproveAsync(CmdMeshApproveParams parameters, CancellationToken cancellationToken) => RunAsync<MeshJoinAnswer>(OrchestratorMethodNames.CmdMeshApprove, parameters, cancellationToken);

    public Task<MeshJoinAnswer> CmdMeshRefuseAsync(CmdMeshRefuseParams parameters, CancellationToken cancellationToken) => RunAsync<MeshJoinAnswer>(OrchestratorMethodNames.CmdMeshRefuse, parameters, cancellationToken);

    public Task<string?> CmdUpdateAcceptAsync(CmdUpdateAcceptParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdUpdateAccept, parameters, cancellationToken, nullable: true);

    public Task<string?> CmdUpdateDeclineAsync(CmdUpdateDeclineParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdUpdateDecline, parameters, cancellationToken, nullable: true);

    public Task<bool> CmdCliNewAsync(CmdCliNewParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdCliNew, parameters, cancellationToken);

    public Task<IReadOnlyList<CliProvider>> CmdCliProvidersAsync(CmdCliProvidersParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<CliProvider>>(OrchestratorMethodNames.CmdCliProviders, parameters, cancellationToken);

    public Task<bool> CmdTabCloseAsync(CmdTabCloseParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabClose, parameters, cancellationToken);

    public Task<bool> CmdTabRenameAsync(CmdTabRenameParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabRename, parameters, cancellationToken);

    public Task<bool> CmdTabRestartAsync(CmdTabRestartParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabRestart, parameters, cancellationToken);
    public Task<string> CmdCliAllToChatAsync(CmdCliAllToChatParams parameters, CancellationToken cancellationToken) => RunAsync<string>(OrchestratorMethodNames.CmdCliAllToChat, parameters, cancellationToken);
    public Task<string?> CmdCliToChatAsync(CmdCliToChatParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdCliToChat, parameters, cancellationToken, nullable: true);

    public Task<string?> CmdTermPasteImageAsync(CmdTermPasteImageParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdTermPasteImage, parameters, cancellationToken, nullable: true);

    public Task<bool> CmdCliVisibleAsync(CmdCliVisibleParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdCliVisible, parameters, cancellationToken);

    public Task<bool> CmdCliFocusAsync(CmdCliFocusParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdCliFocus, parameters, cancellationToken);
    public Task<IReadOnlyList<string>> CmdCliPeekAsync(CmdCliPeekParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<string>>(OrchestratorMethodNames.CmdCliPeek, parameters, cancellationToken);
    public Task<CliKeysSent> CmdCliAnswerAsync(CmdCliAnswerParams parameters, CancellationToken cancellationToken) => RunAsync<CliKeysSent>(OrchestratorMethodNames.CmdCliAnswer, parameters, cancellationToken);
    public Task<CliKeysSent> CmdCliReplyAsync(CmdCliReplyParams parameters, CancellationToken cancellationToken) => RunAsync<CliKeysSent>(OrchestratorMethodNames.CmdCliReply, parameters, cancellationToken);
    public Task<bool> CmdCliSoloAsync(CmdCliSoloParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdCliSolo, parameters, cancellationToken);
    public Task<double> CmdCliTileAsync(CmdCliTileParams parameters, CancellationToken cancellationToken) => RunAsync<double>(OrchestratorMethodNames.CmdCliTile, parameters, cancellationToken);
    public Task<CliRoom> CmdCliRoomAsync(CmdCliRoomParams parameters, CancellationToken cancellationToken) => RunAsync<CliRoom>(OrchestratorMethodNames.CmdCliRoom, parameters, cancellationToken);
    public Task<bool> CmdLoginSetCliWindowsAsync(CmdLoginSetCliWindowsParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdLoginSetCliWindows, parameters, cancellationToken);

    public Task<CliPidsResult> CmdCliPidsAsync(CmdCliPidsParams parameters, CancellationToken cancellationToken) => RunAsync<CliPidsResult>(OrchestratorMethodNames.CmdCliPids, parameters, cancellationToken);

    public Task<bool> CmdTabUndockAsync(CmdTabUndockParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabUndock, parameters, cancellationToken);

    public Task<bool> CmdTabDockAsync(CmdTabDockParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabDock, parameters, cancellationToken);

    public Task<IReadOnlyList<UndockedTab>> CmdTabUndockedAsync(CmdTabUndockedParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<UndockedTab>>(OrchestratorMethodNames.CmdTabUndocked, parameters, cancellationToken);

    public Task<bool> CmdDesktopPinAsync(CmdDesktopPinParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdDesktopPin, parameters, cancellationToken);

    public Task<bool> CmdTimelapseDueAsync(CmdTimelapseDueParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTimelapseDue, parameters, cancellationToken);

    public Task<bool> CmdTimelapseFrameAsync(CmdTimelapseFrameParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTimelapseFrame, parameters, cancellationToken);

    public Task<bool> CmdBroadcastPauseAsync(CmdBroadcastPauseParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdBroadcastPause, parameters, cancellationToken);

    public Task<bool> CmdPresenceReportAsync(CmdPresenceReportParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdPresenceReport, parameters, cancellationToken);

    public Task<bool> CmdTabMoveAsync(CmdTabMoveParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabMove, parameters, cancellationToken);

    public Task<bool> CmdTabsReorderAsync(CmdTabsReorderParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabsReorder, parameters, cancellationToken);

    public Task<bool> CmdLoginsReorderAsync(CmdLoginsReorderParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdLoginsReorder, parameters, cancellationToken);

    public Task<bool> CmdDaemonRestartAsync(CmdDaemonRestartParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdDaemonRestart, parameters, cancellationToken);

    public Task<bool> CmdProjectOpenAsync(CmdProjectOpenParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdProjectOpen, parameters, cancellationToken);
    public Task<string?> CmdProjectCreateAsync(CmdProjectCreateParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdProjectCreate, parameters, cancellationToken, nullable: true);

    public Task<string?> CmdSidebarDockAsync(CmdSidebarDockParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdSidebarDock, parameters, cancellationToken, nullable: true);

    public Task<string?> CmdSidebarRedeployAsync(CmdSidebarRedeployParams parameters, CancellationToken cancellationToken) => RunAsync<string?>(OrchestratorMethodNames.CmdSidebarRedeploy, parameters, cancellationToken, nullable: true);

    public Task<bool> CmdProjectsRefreshAsync(CmdProjectsRefreshParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdProjectsRefresh, parameters, cancellationToken);

    public Task<IReadOnlyList<Ui.Contract.DiscoveredRepo>> CmdProjectsDiscoverAsync(CmdProjectsDiscoverParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<Ui.Contract.DiscoveredRepo>>(OrchestratorMethodNames.CmdProjectsDiscover, parameters, cancellationToken);

    public Task<long> CmdProjectsAddAsync(CmdProjectsAddParams parameters, CancellationToken cancellationToken) => RunAsync<long>(OrchestratorMethodNames.CmdProjectsAdd, parameters, cancellationToken);

    public Task<HostInstruction> CmdCommitStartAsync(CmdCommitStartParams parameters, CancellationToken cancellationToken) => RunAsync<HostInstruction>(OrchestratorMethodNames.CmdCommitStart, parameters, cancellationToken);

    public Task<IReadOnlyList<ProjectChanges>> CmdCommitChangesAsync(CmdCommitChangesParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<ProjectChanges>>(OrchestratorMethodNames.CmdCommitChanges, parameters, cancellationToken);

    public Task<CommitRunResult> CmdCommitRunAsync(CmdCommitRunParams parameters, CancellationToken cancellationToken) => RunAsync<CommitRunResult>(OrchestratorMethodNames.CmdCommitRun, parameters, cancellationToken);

    public Task<long> CmdCommitAllAsync(CmdCommitAllParams parameters, CancellationToken cancellationToken) => RunAsync<long>(OrchestratorMethodNames.CmdCommitAll, parameters, cancellationToken);

    public Task<bool> CmdLoginSetColourAsync(CmdLoginSetColourParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdLoginSetColour, parameters, cancellationToken);

    public Task<bool> CmdUnattendedPauseAllAsync(CmdUnattendedPauseAllParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUnattendedPauseAll, parameters, cancellationToken);

    public Task<bool> CmdUnattendedResumeAllAsync(CmdUnattendedResumeAllParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdUnattendedResumeAll, parameters, cancellationToken);

    public Task<long> CmdAllocateSetAsync(CmdAllocateSetParams parameters, CancellationToken cancellationToken) => RunAsync<long>(OrchestratorMethodNames.CmdAllocateSet, parameters, cancellationToken);
    public Task<long> CmdPacingSetAsync(CmdPacingSetParams parameters, CancellationToken cancellationToken) => RunAsync<long>(OrchestratorMethodNames.CmdPacingSet, parameters, cancellationToken);

    public Task<bool> CmdGuardReclaimAsync(CmdGuardReclaimParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdGuardReclaim, parameters, cancellationToken);

    public Task<bool> CmdGuardSetThresholdsAsync(CmdGuardSetThresholdsParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdGuardSetThresholds, parameters, cancellationToken);

    public Task<bool> CmdGuardHoldAsync(CmdGuardHoldParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdGuardHold, parameters, cancellationToken);

    public Task<bool> CmdAuditRunAsync(CmdAuditRunParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdAuditRun, parameters, cancellationToken);

    public Task<bool> CmdLayoutSidebarWidthAsync(CmdLayoutSidebarWidthParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdLayoutSidebarWidth, parameters, cancellationToken);

    public Task<bool> CmdWelcomeRecheckAsync(CmdWelcomeRecheckParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeRecheck, parameters, cancellationToken);

    public Task<bool> CmdWelcomeToolsInstallAsync(CmdWelcomeToolsInstallParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeToolsInstall, parameters, cancellationToken);

    public Task<bool> CmdWelcomeGithubConnectAsync(CmdWelcomeGithubConnectParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeGithubConnect, parameters, cancellationToken);

    public Task<bool> CmdWelcomeClaudeSignInAsync(CmdWelcomeClaudeSignInParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeClaudeSignIn, parameters, cancellationToken);

    public Task<bool> CmdWelcomeWorkspaceStartEmptyAsync(CmdWelcomeWorkspaceStartEmptyParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeWorkspaceStartEmpty, parameters, cancellationToken);

    public Task<bool> CmdWelcomeWorkspaceUseAsync(CmdWelcomeWorkspaceUseParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeWorkspaceUse, parameters, cancellationToken);

    public Task<bool> CmdWelcomeRepoCreateAsync(CmdWelcomeRepoCreateParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeRepoCreate, parameters, cancellationToken);

    public Task<bool> CmdWelcomeBuildAsync(CmdWelcomeBuildParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeBuild, parameters, cancellationToken);

    public Task<bool> CmdWelcomeBuildAnswerAsync(CmdWelcomeBuildAnswerParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdWelcomeBuildAnswer, parameters, cancellationToken);

    public Task<bool> CmdSettingsOpenVaultAsync(CmdSettingsOpenVaultParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSettingsOpenVault, parameters, cancellationToken);

    public Task<bool> CmdTabSetColourAsync(CmdTabSetColourParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTabSetColour, parameters, cancellationToken);

    public Task<bool> CmdTermKeyAsync(CmdTermKeyParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdTermKey, parameters, cancellationToken);

    public Task<ProviderChoices> CmdProvidersListAsync(CmdProvidersListParams parameters, CancellationToken cancellationToken) => RunAsync<ProviderChoices>(OrchestratorMethodNames.CmdProvidersList, parameters, cancellationToken);

    public Task<bool> CmdProvidersSetModelAsync(CmdProvidersSetModelParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdProvidersSetModel, parameters, cancellationToken);

    public Task<bool> CmdProvidersSetDefaultAsync(CmdProvidersSetDefaultParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdProvidersSetDefault, parameters, cancellationToken);

    public Task<ProjectSettingsAnswer> CmdProjectSettingsAsync(CmdProjectSettingsParams parameters, CancellationToken cancellationToken) => RunAsync<ProjectSettingsAnswer>(OrchestratorMethodNames.CmdProjectSettings, parameters, cancellationToken);

    public Task<bool> CmdLayoutCompactAsync(CmdLayoutCompactParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdLayoutCompact, parameters, cancellationToken);

    public Task<bool> CmdWallWatchAsync(CmdWallWatchParams parameters, CancellationToken cancellationToken)
    {
        if (calls.Context is { } call) WallModel.For(model).EndWith(call.Session.Closed);
        return RunAsync<bool>(OrchestratorMethodNames.CmdWallWatch, parameters, cancellationToken);
    }


    public Task<bool> CmdSettingsSetAsync(CmdSettingsSetParams parameters, CancellationToken cancellationToken) => RunAsync<bool>(OrchestratorMethodNames.CmdSettingsSet, parameters, cancellationToken);
    public Task<IReadOnlyList<SettingInfo>> CmdSettingsListAsync(CmdSettingsListParams parameters, CancellationToken cancellationToken) => RunAsync<IReadOnlyList<SettingInfo>>(OrchestratorMethodNames.CmdSettingsList, parameters, cancellationToken);

    public Task<ChatLaunch> ChatLaunchEnvAsync(ChatLaunchEnvParams parameters, CancellationToken cancellationToken) => Task.FromResult(chatLaunch.LaunchEnv(parameters));

    public Task<FlowReported> FlowReportAsync(FlowReportParams parameters, CancellationToken cancellationToken) => Task.FromResult(flowReport.Report(parameters));

    /// <summary>Runs <paramref name="method"/> on the model's commands with <paramref name="parameters"/> as JSON (the contract's
    /// names are the Core records' web-cased ones) and reads its result back as <typeparamref name="TResult"/>; a null result only when
    /// <paramref name="nullable"/>.</summary>
    private async Task<TResult> RunAsync<TResult>(string method, object parameters, CancellationToken cancellationToken, bool nullable = false)
    {
        var commands = model.Commands;
        if (commands.Find(method) is not { } command)
            throw new HostMethodException(UnknownCommandCode, $"{method} isn't a dashboard command.", new { method });
        if (!command.Handled)
            throw new HostMethodException(NotAvailableHereCode, $"{method} is not available in UiHost yet.", new { method });

        var outcome = await commands.InvokeAsync(method, JsonSerializer.SerializeToElement(parameters, parameters.GetType(), Web), cancellationToken).ConfigureAwait(false);
        if (!outcome.Ok)
            throw new HostMethodException(RefusedCode, string.Join(" ", outcome.Problems), new { method, problems = outcome.Problems });
        if (outcome.Result is TResult same) return same;
        if (nullable && outcome.Result is null) return default!;
        return JsonSerializer.SerializeToElement(outcome.Result, Web).Deserialize<TResult>(Web)
            ?? throw new InvalidOperationException($"{method} returned no {typeof(TResult).Name}.");
    }
}
