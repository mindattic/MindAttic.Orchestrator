namespace MindAttic.SideBar.Settings;

/// <summary>
/// The activity, status, billing, reminder, audit and daemon-mail timings and thresholds that were constants, each a Vault setting
/// (M.ORCH-T2366): applied whenever <see cref="JsonStore"/> loads the settings (as <see cref="Sessions.SessionTimings"/>), so the CLI,
/// the daemon and the dashboard all run on the saved values; until then, the settings' defaults. A value that isn't positive reads as its default.
/// </summary>
public static class ActivityTunables
{
    private static OrchestratorSettings settings = new();

    /// <summary>Takes the values from <paramref name="s"/>.</summary>
    public static void Apply(OrchestratorSettings s) => settings = s;

    /// <summary><see cref="OrchestratorSettings.WatchdogRecentMinutes"/> as a span.</summary>
    public static TimeSpan WatchdogRecent => TimeSpan.FromMinutes(settings.WatchdogRecentMinutes > 0 ? settings.WatchdogRecentMinutes : OrchestratorSettings.DefaultWatchdogRecentMinutes);

    /// <summary><see cref="OrchestratorSettings.TranscriptHotMinutes"/> as a span.</summary>
    public static TimeSpan TranscriptHot => TimeSpan.FromMinutes(settings.TranscriptHotMinutes > 0 ? settings.TranscriptHotMinutes : OrchestratorSettings.DefaultTranscriptHotMinutes);

    /// <summary><see cref="OrchestratorSettings.TranscriptFullCheckMinutes"/> as a span.</summary>
    public static TimeSpan TranscriptFullCheck => TimeSpan.FromMinutes(settings.TranscriptFullCheckMinutes > 0 ? settings.TranscriptFullCheckMinutes : OrchestratorSettings.DefaultTranscriptFullCheckMinutes);

    /// <summary><see cref="OrchestratorSettings.ContextLoadCacheMilliseconds"/> as a span.</summary>
    public static TimeSpan ContextLoadCache => TimeSpan.FromMilliseconds(settings.ContextLoadCacheMilliseconds > 0 ? settings.ContextLoadCacheMilliseconds : OrchestratorSettings.DefaultContextLoadCacheMilliseconds);

    /// <summary><see cref="OrchestratorSettings.ArrangeHoldMaxSnaps"/>.</summary>
    public static int ArrangeHoldMaxSnaps => settings.ArrangeHoldMaxSnaps > 0 ? settings.ArrangeHoldMaxSnaps : OrchestratorSettings.DefaultArrangeHoldMaxSnaps;

    /// <summary><see cref="OrchestratorSettings.ArrangeMinWidth"/>.</summary>
    public static int ArrangeMinWidth => settings.ArrangeMinWidth > 0 ? settings.ArrangeMinWidth : OrchestratorSettings.DefaultArrangeMinWidth;

    /// <summary><see cref="OrchestratorSettings.ArrangeMinHeight"/>.</summary>
    public static int ArrangeMinHeight => settings.ArrangeMinHeight > 0 ? settings.ArrangeMinHeight : OrchestratorSettings.DefaultArrangeMinHeight;

    /// <summary><see cref="OrchestratorSettings.SideBarPollSeconds"/> as a span.</summary>
    public static TimeSpan SideBarPoll => OrchestratorSettings.SecondsSpan(settings.SideBarPollSeconds > 0 ? settings.SideBarPollSeconds : OrchestratorSettings.DefaultSideBarPollSeconds, 0.1);

    /// <summary><see cref="OrchestratorSettings.SideBarPollPriority"/>; anything unknown is the lowest.</summary>
    public static ThreadPriority SideBarPollPriority =>
        Enum.TryParse<ThreadPriority>(settings.SideBarPollPriority, ignoreCase: true, out var priority) && priority <= ThreadPriority.Normal ? priority : ThreadPriority.Lowest;

    /// <summary><see cref="OrchestratorSettings.SideBarPushGatherMs"/> as a span.</summary>
    public static TimeSpan SideBarPushGather => TimeSpan.FromMilliseconds(settings.SideBarPushGatherMs > 0 ? settings.SideBarPushGatherMs : OrchestratorSettings.DefaultSideBarPushGatherMs);

    /// <summary><see cref="OrchestratorSettings.LoopDetectorWindow"/>.</summary>
    public static int LoopDetectorWindow => settings.LoopDetectorWindow > 0 ? settings.LoopDetectorWindow : OrchestratorSettings.DefaultLoopDetectorWindow;

    /// <summary><see cref="OrchestratorSettings.LoopDetectorThreshold"/>.</summary>
    public static int LoopDetectorThreshold => settings.LoopDetectorThreshold > 0 ? settings.LoopDetectorThreshold : OrchestratorSettings.DefaultLoopDetectorThreshold;

    /// <summary><see cref="OrchestratorSettings.ReminderLateMinutes"/> as a span.</summary>
    public static TimeSpan ReminderLate => TimeSpan.FromMinutes(settings.ReminderLateMinutes > 0 ? settings.ReminderLateMinutes : OrchestratorSettings.DefaultReminderLateMinutes);

    /// <summary><see cref="OrchestratorSettings.ReminderAfterTimeoutMinutes"/> as a span.</summary>
    public static TimeSpan ReminderAfterTimeout => TimeSpan.FromMinutes(settings.ReminderAfterTimeoutMinutes > 0 ? settings.ReminderAfterTimeoutMinutes : OrchestratorSettings.DefaultReminderAfterTimeoutMinutes);

    /// <summary><see cref="OrchestratorSettings.ReminderKeepSentDays"/> as a span.</summary>
    public static TimeSpan ReminderKeepSent => TimeSpan.FromDays(settings.ReminderKeepSentDays > 0 ? settings.ReminderKeepSentDays : OrchestratorSettings.DefaultReminderKeepSentDays);

    /// <summary><see cref="OrchestratorSettings.ApiSpendRateWindowHours"/> as a span.</summary>
    public static TimeSpan ApiSpendRateWindow => TimeSpan.FromHours(settings.ApiSpendRateWindowHours > 0 ? settings.ApiSpendRateWindowHours : OrchestratorSettings.DefaultApiSpendRateWindowHours);

    /// <summary><see cref="OrchestratorSettings.ApiSpendKeepDays"/> as a span.</summary>
    public static TimeSpan ApiSpendKeep => TimeSpan.FromDays(settings.ApiSpendKeepDays > 0 ? settings.ApiSpendKeepDays : OrchestratorSettings.DefaultApiSpendKeepDays);

    /// <summary><see cref="OrchestratorSettings.BillingSwitchRetryMinutes"/> as a span.</summary>
    public static TimeSpan BillingSwitchRetry => TimeSpan.FromMinutes(settings.BillingSwitchRetryMinutes > 0 ? settings.BillingSwitchRetryMinutes : OrchestratorSettings.DefaultBillingSwitchRetryMinutes);

    /// <summary><see cref="OrchestratorSettings.StatusHeartbeatSeconds"/> as a span.</summary>
    public static TimeSpan StatusHeartbeat => TimeSpan.FromSeconds(settings.StatusHeartbeatSeconds > 0 ? settings.StatusHeartbeatSeconds : OrchestratorSettings.DefaultStatusHeartbeatSeconds);

    /// <summary><see cref="OrchestratorSettings.StatusSilentSeconds"/> as a span.</summary>
    public static TimeSpan StatusSilent => TimeSpan.FromSeconds(settings.StatusSilentSeconds > 0 ? settings.StatusSilentSeconds : OrchestratorSettings.DefaultStatusSilentSeconds);

    /// <summary><see cref="OrchestratorSettings.StatusReconnectMaxSeconds"/> as a span.</summary>
    public static TimeSpan StatusReconnectMax => TimeSpan.FromSeconds(settings.StatusReconnectMaxSeconds > 0 ? settings.StatusReconnectMaxSeconds : OrchestratorSettings.DefaultStatusReconnectMaxSeconds);

    /// <summary><see cref="OrchestratorSettings.MailStaleMinutes"/> as a span.</summary>
    public static TimeSpan MailStale => TimeSpan.FromMinutes(settings.MailStaleMinutes > 0 ? settings.MailStaleMinutes : OrchestratorSettings.DefaultMailStaleMinutes);

    /// <summary><see cref="OrchestratorSettings.MailEverySeconds"/> as a span.</summary>
    public static TimeSpan MailEvery => TimeSpan.FromSeconds(settings.MailEverySeconds > 0 ? settings.MailEverySeconds : OrchestratorSettings.DefaultMailEverySeconds);

    /// <summary><see cref="OrchestratorSettings.ConventionAuditMinRepos"/>.</summary>
    public static int ConventionAuditMinRepos => settings.ConventionAuditMinRepos > 0 ? settings.ConventionAuditMinRepos : OrchestratorSettings.DefaultConventionAuditMinRepos;

    /// <summary><see cref="OrchestratorSettings.ConventionAuditMissingThreshold"/>.</summary>
    public static double ConventionAuditMissingThreshold => settings.ConventionAuditMissingThreshold > 0 ? settings.ConventionAuditMissingThreshold : OrchestratorSettings.DefaultConventionAuditMissingThreshold;
}
