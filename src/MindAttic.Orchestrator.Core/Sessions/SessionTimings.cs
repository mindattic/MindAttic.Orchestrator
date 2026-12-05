using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// The sessions' timings, each a Vault setting (M.ORCH-T2896): applied whenever <see cref="JsonStore"/> loads the settings, so
/// the CLI, the daemon and the dashboard all run on the saved values; until then, the settings' defaults.
/// </summary>
public static class SessionTimings
{
    private static OrchestratorSettings settings = new();

    /// <summary>Takes the timings from <paramref name="s"/>.</summary>
    public static void Apply(OrchestratorSettings s) => settings = s;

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
}
