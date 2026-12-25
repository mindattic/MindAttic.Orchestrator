using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// The sessions' timings, each a Vault setting (M.ORCH-T2896): applied whenever <see cref="JsonStore"/> loads the settings, so
/// the CLI, the daemon and the dashboard all run on the saved values; until then, the settings' defaults.
/// </summary>
public static class SessionTimings
{
    private static OrchestratorSettings settings = new();

    /// <summary>Takes the timings from <paramref name="s"/>.</summary>
    public static void Apply(OrchestratorSettings s) => settings = s;

    /// <summary>The <c>mesh.transport</c> setting as last loaded: how a mesh peer's gateway calls go (M.ORCH-T4465).</summary>
    public static string? MeshTransport => settings.Gateway.MeshTransport;

    /// <summary><see cref="OrchestratorSettings.FallbackViewerCheckSeconds"/>.</summary>
    public static TimeSpan FallbackViewersEvery => TimeSpan.FromSeconds(settings.FallbackViewerCheckSeconds);

    /// <summary><see cref="OrchestratorSettings.FallbackViewerUpBackstopSeconds"/>.</summary>
    public static TimeSpan FallbackViewersUpBackstop => TimeSpan.FromSeconds(settings.FallbackViewerUpBackstopSeconds);

    /// <summary><see cref="OrchestratorSettings.FallbackViewerLaunchGraceSeconds"/>.</summary>
    public static TimeSpan FallbackViewersLaunchGrace => TimeSpan.FromSeconds(settings.FallbackViewerLaunchGraceSeconds);

    /// <summary><see cref="OrchestratorSettings.FallbackViewerMaxCrashes"/>.</summary>
    public static int FallbackViewersMaxCrashes => settings.FallbackViewerMaxCrashes;

    /// <summary><see cref="OrchestratorSettings.FallbackViewerMaxCrashDelaySeconds"/>.</summary>
    public static TimeSpan FallbackViewersMaxCrashDelay => TimeSpan.FromSeconds(settings.FallbackViewerMaxCrashDelaySeconds);

    /// <summary><see cref="OrchestratorSettings.FallbackViewerStableRunSeconds"/>.</summary>
    public static TimeSpan FallbackViewersStableRun => TimeSpan.FromSeconds(settings.FallbackViewerStableRunSeconds);

    /// <summary><see cref="OrchestratorSettings.AnsweredQuestionKeepDays"/>, at least a day: a question younger than that still reads
    /// as asking (<see cref="ContextCycler.AskingQuestions"/>).</summary>
    public static TimeSpan AnsweredQuestionsKept => TimeSpan.FromDays(Math.Max(1, settings.AnsweredQuestionKeepDays));

    /// <summary><see cref="OrchestratorSettings.TermSendKeysTimeoutSeconds"/>.</summary>
    public static TimeSpan TermSendKeysTimeout => TimeSpan.FromSeconds(settings.TermSendKeysTimeoutSeconds);

    /// <summary><see cref="OrchestratorSettings.TermSendKeysTrailingFrameMs"/>.</summary>
    public static TimeSpan TermSendKeysTrailingFrameWindow => TimeSpan.FromMilliseconds(settings.TermSendKeysTrailingFrameMs);

    /// <summary><see cref="OrchestratorSettings.TermSessionStillUpSeconds"/>.</summary>
    public static TimeSpan TermSessionStillUpAfter => TimeSpan.FromSeconds(settings.TermSessionStillUpSeconds);

    /// <summary><see cref="OrchestratorSettings.TermSessionPollSeconds"/>.</summary>
    public static TimeSpan TermSessionPollInterval => TimeSpan.FromSeconds(settings.TermSessionPollSeconds);

    /// <summary><see cref="OrchestratorSettings.TermLauncherRegisterWaitSeconds"/>.</summary>
    public static TimeSpan TermLauncherRegisterWait => TimeSpan.FromSeconds(settings.TermLauncherRegisterWaitSeconds);

    /// <summary><see cref="OrchestratorSettings.GatewayListSeconds"/>.</summary>
    public static TimeSpan GatewayListTimeout => TimeSpan.FromSeconds(settings.GatewayListSeconds);

    /// <summary><see cref="OrchestratorSettings.GatewayConnectSeconds"/>.</summary>
    public static TimeSpan GatewayConnectTimeout => TimeSpan.FromSeconds(settings.GatewayConnectSeconds);

    /// <summary><see cref="OrchestratorSettings.PeerTermReattachSeconds"/>, at least a second: how long an attach to a peer's CLI
    /// whose link dropped waits before it asks again (M.ORCH-T5479).</summary>
    public static TimeSpan PeerTermReattach => TimeSpan.FromSeconds(Math.Max(1, settings.PeerTermReattachSeconds));

    /// <summary><see cref="OrchestratorSettings.PeerAttachReattachMaxSeconds"/>, never under <see cref="PeerTermReattach"/>.</summary>
    public static TimeSpan PeerAttachReattachMax => TimeSpan.FromSeconds(Math.Max(PeerTermReattach.TotalSeconds, settings.PeerAttachReattachMaxSeconds));

    /// <summary><see cref="OrchestratorSettings.PeerAttachGiveUpMinutes"/>, at least one.</summary>
    public static TimeSpan PeerAttachGiveUp => TimeSpan.FromMinutes(Math.Max(1, settings.PeerAttachGiveUpMinutes));

    /// <summary><see cref="OrchestratorSettings.PeerAttachGoneTries"/>, at least one.</summary>
    public static int PeerAttachGoneTries => Math.Max(1, settings.PeerAttachGoneTries);

    /// <summary><see cref="OrchestratorSettings.PeerAttachGoneWaitMilliseconds"/>.</summary>
    public static TimeSpan PeerAttachGoneWait => TimeSpan.FromMilliseconds(Math.Max(0, settings.PeerAttachGoneWaitMilliseconds));

    /// <summary><see cref="OrchestratorSettings.PeerCliTries"/>, at least one.</summary>
    public static int PeerCliTries => Math.Max(1, settings.PeerCliTries);

    /// <summary><see cref="OrchestratorSettings.PeerCliRetryMilliseconds"/>.</summary>
    public static TimeSpan PeerCliRetry => TimeSpan.FromMilliseconds(Math.Max(0, settings.PeerCliRetryMilliseconds));

    /// <summary><see cref="OrchestratorSettings.GatewayMintMinutes"/>.</summary>
    public static int GatewayMintMinutes => settings.GatewayMintMinutes;

    /// <summary><see cref="OrchestratorSettings.GatewayTicketsMinutes"/>.</summary>
    public static TimeSpan GatewayTicketsTimeout => TimeSpan.FromMinutes(settings.GatewayTicketsMinutes);

    /// <summary><see cref="OrchestratorSettings.DaemonAskWaitSeconds"/>.</summary>
    public static TimeSpan DaemonAskWait => TimeSpan.FromSeconds(Math.Clamp(settings.DaemonAskWaitSeconds, 5, 600));

    /// <summary><see cref="OrchestratorSettings.DaemonWatchSeconds"/>.</summary>
    public static TimeSpan DaemonWatchEvery => TimeSpan.FromSeconds(Math.Clamp(settings.DaemonWatchSeconds, 5, 3600));

    /// <summary><see cref="OrchestratorSettings.DaemonRestartMaxSeconds"/>.</summary>
    public static TimeSpan DaemonRestartMax => TimeSpan.FromSeconds(Math.Clamp(settings.DaemonRestartMaxSeconds, 1, 86400));

    /// <summary><see cref="OrchestratorSettings.GatewayFirstRetryMinutes"/>.</summary>
    public static TimeSpan GatewayFirstRetry => TimeSpan.FromMinutes(settings.GatewayFirstRetryMinutes);

    /// <summary><see cref="OrchestratorSettings.GatewayMaxRetryMinutes"/>.</summary>
    public static TimeSpan GatewayMaxRetry => TimeSpan.FromMinutes(settings.GatewayMaxRetryMinutes);

    /// <summary><see cref="OrchestratorSettings.GatewayHealthyMinutes"/>.</summary>
    public static TimeSpan GatewayHealthy => TimeSpan.FromMinutes(settings.GatewayHealthyMinutes);

    /// <summary><see cref="OrchestratorSettings.BackgroundJobStartedBeforeSeconds"/>.</summary>
    public static TimeSpan BackgroundJobStartedBefore => TimeSpan.FromSeconds(settings.BackgroundJobStartedBeforeSeconds);

    /// <summary><see cref="OrchestratorSettings.BackgroundJobStartedAfterSeconds"/>.</summary>
    public static TimeSpan BackgroundJobStartedAfter => TimeSpan.FromSeconds(settings.BackgroundJobStartedAfterSeconds);

    /// <summary><see cref="OrchestratorSettings.BackgroundJobMarkLifeHours"/>.</summary>
    public static TimeSpan BackgroundJobMarkLife => TimeSpan.FromHours(settings.BackgroundJobMarkLifeHours);

    /// <summary><see cref="OrchestratorSettings.SubagentMarkLifeHours"/>.</summary>
    public static TimeSpan SubagentMarkLife => TimeSpan.FromHours(settings.SubagentMarkLifeHours);

    /// <summary><see cref="OrchestratorSettings.SubagentIdleLifeMinutes"/>.</summary>
    public static TimeSpan SubagentIdleLife => TimeSpan.FromMinutes(settings.SubagentIdleLifeMinutes);

    /// <summary><see cref="OrchestratorSettings.TermGrantDefaultInteractMinutes"/>.</summary>
    public static TimeSpan TermGrantDefaultInteract => TimeSpan.FromMinutes(settings.TermGrantDefaultInteractMinutes);

    /// <summary><see cref="OrchestratorSettings.TermGrantMaxForDays"/>.</summary>
    public static TimeSpan TermGrantMaxFor => TimeSpan.FromDays(settings.TermGrantMaxForDays);

    /// <summary><see cref="OrchestratorSettings.ProjectCommitGitSeconds"/>.</summary>
    public static TimeSpan ProjectCommitGitTimeout => TimeSpan.FromSeconds(settings.ProjectCommitGitSeconds);

    /// <summary><see cref="OrchestratorSettings.MachineSetupGitSeconds"/>.</summary>
    public static TimeSpan MachineSetupGitTimeout => TimeSpan.FromSeconds(settings.MachineSetupGitSeconds);

    /// <summary><see cref="OrchestratorSettings.MachineSetupDbBackMinutes"/>.</summary>
    public static TimeSpan MachineSetupDbBackTimeout => TimeSpan.FromMinutes(settings.MachineSetupDbBackMinutes);

    /// <summary><see cref="OrchestratorSettings.MachineSetupDbSyncMinutes"/>.</summary>
    public static TimeSpan MachineSetupDbSyncTimeout => TimeSpan.FromMinutes(settings.MachineSetupDbSyncMinutes);

    /// <summary><see cref="OrchestratorSettings.MachineSetupNetshSeconds"/>.</summary>
    public static TimeSpan MachineSetupNetshTimeout => TimeSpan.FromSeconds(settings.MachineSetupNetshSeconds);

    /// <summary><see cref="OrchestratorSettings.SqlFreshnessWingetSeconds"/>.</summary>
    public static TimeSpan SqlFreshnessWingetTimeout => TimeSpan.FromSeconds(settings.SqlFreshnessWingetSeconds);

    /// <summary><see cref="OrchestratorSettings.SqlFreshnessGitSeconds"/>.</summary>
    public static TimeSpan SqlFreshnessGitTimeout => TimeSpan.FromSeconds(settings.SqlFreshnessGitSeconds);
}
