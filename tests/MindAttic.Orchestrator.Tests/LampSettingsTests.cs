using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Settings;
using MindAttic.Vault.Credentials;
using MindAttic.Vault.Launch;
using MindAttic.Vault.Settings;
using MindAttic.Vault.Settings.Manifest;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// LAMP (M.ORCH-T1308): the orchestrator's app-level settings live in MindAttic Vault (<see cref="OrchestratorVaultSettings"/>,
/// <c>%LOCALAPPDATA%\MindAttic\Orchestrator\settings.json</c>), overlaid on the database's settings row, which the hooks keep
/// reading. One test case per setting proves it end to end: today's row value is imported into the Vault once, the Vault's value
/// is the one the app reads, and an edit in Vault.Desktop reaches the row the hooks read. Every test here has its own scratch
/// database (<see cref="OrchestratorDbPerTestAttribute"/>) and Vault folder; <c>VaultIsolation</c> keeps the real AppData out.
/// </summary>
public sealed class LampSettingsTests
{
    private const string Prefix = "MindAttic:Settings:Orchestrator:";

    private string dir = "";
    private string storeDir = "";
    private JsonSettingsStore<OrchestratorVaultSettings> vault = null!;
    private IVaultDesktopLauncher launcherBefore = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-lamp-" + Guid.NewGuid().ToString("N"));
        storeDir = Path.Combine(dir, "store");
        vault = new JsonSettingsStore<OrchestratorVaultSettings>(Path.Combine(dir, "vault", OrchestratorVaultSettings.AppId));
        launcherBefore = VaultSettings.Launcher;
    }

    [TearDown]
    public void TearDown()
    {
        VaultSettings.Launcher = launcherBefore;
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The store as the orchestrator runs it: the Vault overlaid on the row.</summary>
    private JsonStore Store() => new(storeDir, vault: vault);

    /// <summary>The row alone, as the store was before LAMP and as the hooks read it.</summary>
    private JsonStore Row() => new(storeDir);

    // ── One test per setting ──────────────────────────────────────────────

    /// <summary>One setting: its manifest name; how today's row is given value <see cref="Old"/>; how Vault.Desktop sets
    /// <see cref="New"/>; and what the app reads it as.</summary>
    public sealed record SettingCase(string Name, Func<OrchestratorSettings, OrchestratorSettings> PutOld, object? Old,
        Action<OrchestratorVaultSettings> PutNew, object? New, Func<OrchestratorSettings, object?> Read)
    {
        public override string ToString() => Name;
    }

    private static SettingCase Case(string name, Func<OrchestratorSettings, OrchestratorSettings> putOld, object? old,
        Action<OrchestratorVaultSettings> putNew, object? @new, Func<OrchestratorSettings, object?> read) => new(name, putOld, old, putNew, @new, read);

    public static IEnumerable<TestCaseData> Cases() => All.Select(c => new TestCaseData(c).SetName("Setting_" + c.Name.Replace(':', '_')));

    public static readonly IReadOnlyList<SettingCase> All =
    [
        // Budget
        Case("blockBudget", s => s with { BlockBudget = 20_000_000 }, 20_000_000L, v => v.BlockBudget = 35_000_000, 35_000_000L, s => s.BlockBudget),
        Case("weeklyBudget", s => s with { WeeklyBudget = 150_000_000 }, 150_000_000L, v => v.WeeklyBudget = 90_000_000, 90_000_000L, s => s.WeeklyBudget),
        Case("weeklyReset", s => s with { WeeklyReset = "Monday 09:00" }, "Monday 09:00", v => v.WeeklyReset = "Tuesday 17:00", "Tuesday 17:00", s => s.WeeklyReset),
        Case("warnPercent", s => s with { WarnPercent = 70 }, 70, v => v.WarnPercent = 85, 85, s => s.WarnPercent),
        Case("weeklyReservePercent", s => s with { WeeklyReservePercent = 5 }, 5, v => v.WeeklyReservePercent = 20, 20, s => s.WeeklyReservePercent),
        // Pacing
        Case("pacing", s => s with { Pacing = false }, false, v => v.Pacing = true, true, s => s.Pacing),
        Case("paceTargetPercent", s => s with { PaceTargetPercent = 90 }, 90, v => v.PaceTargetPercent = 95, 95, s => s.PaceTargetPercent),
        Case("paceGuardStartPercent", s => s with { PaceGuardStartPercent = 80 }, 80d, v => v.PaceGuardStartPercent = 85, 85d, s => s.PaceGuardStartPercent),
        Case("weeklyPaceTargetPercent", s => s with { WeeklyPaceTargetPercent = 90 }, 90d, v => v.WeeklyPaceTargetPercent = 80, 80d, s => s.WeeklyPaceTargetPercent),
        Case("exemptCommands", s => s with { ExemptCommands = ["/pacing", "/deploy", "/run"] }, new[] { "/pacing", "/deploy", "/run" },
            v => v.ExemptCommands = ["/commit"], new[] { "/commit" }, s => s.ExemptCommands),
        Case("reportFreshMinutes", s => s with { ReportFreshMinutes = 5 }, 5, v => v.ReportFreshMinutes = 9, 9, s => s.ReportFreshMinutes),
        Case("providerCapPercent", s => s with { ProviderCapPercent = 80 }, 80, v => v.ProviderCapPercent = 60, 60, s => s.ProviderCapPercent),
        Case("weeklyAwareLinePercent", s => s with { WeeklyAwareLinePercent = 70 }, 70, v => v.WeeklyAwareLinePercent = 60, 60, s => s.WeeklyAwareLinePercent),
        Case("paceCurveK", s => s with { PaceCurveK = 0.1 }, 0.1, v => v.PaceCurveK = 0.8, 0.8, s => s.PaceCurveK),
        Case("maxAgentDelaySeconds", s => s with { MaxAgentDelaySeconds = 120 }, 120, v => v.MaxAgentDelaySeconds = 30, 30, s => s.MaxAgentDelaySeconds),
        Case("throttleStartPercent", s => s with { ThrottleStartPercent = 60 }, 60.0, v => v.ThrottleStartPercent = 40, 40.0, s => s.ThrottleStartPercent),
        Case("throttleRampExponent", s => s with { ThrottleRampExponent = 3 }, 3.0, v => v.ThrottleRampExponent = 1, 1.0, s => s.ThrottleRampExponent),
        Case("agentAbort", s => s with { AgentAbort = false }, false, v => v.AgentAbort = true, true, s => s.AgentAbort),
        Case("agentAbortAfterMinutes", s => s with { AgentAbortAfterMinutes = 7 }, 7, v => v.AgentAbortAfterMinutes = 12, 12, s => s.AgentAbortAfterMinutes),
        Case("headroomPerSubagentPercent", s => s with { HeadroomPerSubagentPercent = 3 }, 3d, v => v.HeadroomPerSubagentPercent = 5, 5d, s => s.HeadroomPerSubagentPercent),
        Case("burstMarginFromPercent", s => s with { BurstMarginFromPercent = 96 }, 96d, v => v.BurstMarginFromPercent = 90, 90d, s => s.BurstMarginFromPercent),
        Case("stopBurstMarginPercent", s => s with { StopBurstMarginPercent = 2 }, 2d, v => v.StopBurstMarginPercent = 4, 4d, s => s.StopBurstMarginPercent),
        // Scheduler
        Case("allocate", s => s with { Allocate = false }, false, v => v.Allocate = true, true, s => s.Allocate),
        Case("maxConcurrentSessions", s => s with { MaxConcurrentSessions = 6 }, 6, v => v.MaxConcurrentSessions = 9, 9, s => s.MaxConcurrentSessions),
        Case("maxSessionsPerRepo", s => s with { MaxSessionsPerRepo = 3 }, 3, v => v.MaxSessionsPerRepo = 1, 1, s => s.MaxSessionsPerRepo),
        Case("maxClisPerLogin", s => s with { MaxClisPerLogin = 0 }, 0, v => v.MaxClisPerLogin = 1, 1, s => s.MaxClisPerLogin),
        Case("maxSubagents", s => s with { MaxSubagents = 8 }, 8, v => v.MaxSubagents = 24, 24, s => s.MaxSubagents),
        Case("defaultProvider", s => s with { DefaultProvider = "Gemini" }, "Gemini", v => v.DefaultProvider = "Kimi", "Kimi", s => s.DefaultProvider),
        Case("keepGoing", s => s with { KeepGoing = false }, false, v => v.KeepGoing = true, true, s => s.KeepGoing),
        Case("resumeAfterReset", s => s with { ResumeAfterReset = false }, false, v => v.ResumeAfterReset = true, true, s => s.ResumeAfterReset),
        Case("quietHours", s => s with { QuietHours = ["22:00-07:00"] }, new[] { "22:00-07:00" }, v => v.QuietHours = ["12:00-13:00", "23:00-06:00"],
            new[] { "12:00-13:00", "23:00-06:00" }, s => s.QuietHours),
        Case("allocateSkip", s => s with { AllocateSkip = ["Prose"] }, new[] { "Prose" }, v => v.AllocateSkip = ["GTFO.EZ"], new[] { "GTFO.EZ" }, s => s.AllocateSkip),
        Case("allocateHandMinutes", s => s with { AllocateHandMinutes = 20 }, 20, v => v.AllocateHandMinutes = 0, 0, s => s.AllocateHandMinutes),
        Case("staleAfterHours", s => s with { StaleAfterHours = 24 }, 24, v => v.StaleAfterHours = 6, 6, s => s.StaleAfterHours),
        Case("waveOrder", s => s with { WaveOrder = false }, false, v => v.WaveOrder = true, true, s => s.WaveOrder),
        Case("contextCyclePercent", s => s with { ContextCyclePercent = 70 }, 70, v => v.ContextCyclePercent = 90, 90, s => s.ContextCyclePercent),
        Case("orphanRedispatches", s => s with { OrphanRedispatches = 0 }, 0, v => v.OrphanRedispatches = 5, 5, s => s.OrphanRedispatches),
        Case("orphanQuietMinutes", s => s with { OrphanQuietMinutes = 30 }, 30, v => v.OrphanQuietMinutes = 45, 45, s => s.OrphanQuietMinutes),
        Case("inboxAlerts", s => s with { InboxAlerts = false }, false, v => v.InboxAlerts = true, true, s => s.InboxAlerts),
        Case("nagAlerts", s => s with { NagAlerts = false }, false, v => v.NagAlerts = true, true, s => s.NagAlerts),
        Case("editClaims", s => s with { EditClaims = "Off" }, "Off", v => v.EditClaims = "Block", "Block", s => s.EditClaims),
        Case("editClaimMinutes", s => s with { EditClaimMinutes = 45 }, 45d, v => v.EditClaimMinutes = 10, 10d, s => s.EditClaimMinutes),
        Case("dbBusyRetries", s => s with { DbBusyRetries = 3 }, 3, v => v.DbBusyRetries = 10, 10, s => s.DbBusyRetries),
        // Logins
        Case("autoLogin", s => s with { AutoLogin = false }, false, v => v.AutoLogin = true, true, s => s.AutoLogin),
        Case("rebalanceLogins", s => s with { RebalanceLogins = false }, false, v => v.RebalanceLogins = true, true, s => s.RebalanceLogins),
        // Reviews
        Case("reviewDiffLines", s => s with { ReviewDiffLines = -1 }, -1, v => v.ReviewDiffLines = 50, 50, s => s.ReviewDiffLines),
        Case("reviewDiffMaxChars", s => s with { ReviewDiffMaxChars = 200_000 }, 200_000, v => v.ReviewDiffMaxChars = 50_000, 50_000, s => s.ReviewDiffMaxChars),
        Case("reviewTimeoutMinutes", s => s with { ReviewTimeoutMinutes = 30 }, 30, v => v.ReviewTimeoutMinutes = 5, 5, s => s.ReviewTimeoutMinutes),
        Case("riskyFiles", s => s with { RiskyFiles = ["*run.ps1"] }, new[] { "*run.ps1" }, v => v.RiskyFiles = ["*/hooks/*", "*Pacer.cs"],
            new[] { "*/hooks/*", "*Pacer.cs" }, s => s.RiskyFiles),
        // Alerts
        Case("psstAlertTo", s => s with { PsstAlertTo = "" }, "", v => v.PsstAlertTo = "920 555 0101", "920 555 0101", s => s.PsstAlertTo),
        Case("notifyUrl", s => s with { NotifyUrl = "https://ntfy.sh/old-topic" }, "https://ntfy.sh/old-topic", v => v.NotifyUrl = "https://ntfy.sh/new-topic",
            "https://ntfy.sh/new-topic", s => s.NotifyUrl),
        Case("diskWarnGb", s => s with { DiskWarnGb = 30 }, 30d, v => v.DiskWarnGb = 0, 0d, s => s.DiskWarnGb),
        Case("diskCriticalGb", s => s with { DiskCriticalGb = 2 }, 2d, v => v.DiskCriticalGb = 8.5, 8.5, s => s.DiskCriticalGb),
        Case("diskCleanupGb", s => s with { DiskCleanupGb = 30 }, 30d, v => v.DiskCleanupGb = 0, 0d, s => s.DiskCleanupGb),
        Case("diskHoldGb", s => s with { DiskHoldGb = 5 }, 5d, v => v.DiskHoldGb = 0, 0d, s => s.DiskHoldGb),
        Case("diskHoldResumeMarginGb", s => s with { DiskHoldResumeMarginGb = 2 }, 2d, v => v.DiskHoldResumeMarginGb = 3.5, 3.5, s => s.DiskHoldResumeMarginGb),
        Case("tempRetentionHours", s => s with { TempRetentionHours = 48 }, 48d, v => v.TempRetentionHours = 72, 72d, s => s.TempRetentionHours),
        Case("scratchLeaseHours", s => s with { ScratchLeaseHours = 48 }, 48d, v => v.ScratchLeaseHours = 24, 24d, s => s.ScratchLeaseHours),
        Case("ledgerSweepDryRun", s => s with { LedgerSweepDryRun = true }, true, v => v.LedgerSweepDryRun = false, false, s => s.LedgerSweepDryRun),
        Case("ledgerSweepQuietMinutes", s => s with { LedgerSweepQuietMinutes = 30 }, 30d, v => v.LedgerSweepQuietMinutes = 5, 5d, s => s.LedgerSweepQuietMinutes),
        Case("ledgerSweepLeftoverHours", s => s with { LedgerSweepLeftoverHours = 24 }, 24d, v => v.LedgerSweepLeftoverHours = 6, 6d, s => s.LedgerSweepLeftoverHours),
        Case("ledgerSweepBuildOutputHours", s => s with { LedgerSweepBuildOutputHours = 72 }, 72d, v => v.LedgerSweepBuildOutputHours = 0, 0d, s => s.LedgerSweepBuildOutputHours),
        Case("ledgerSweepHistoryDays", s => s with { LedgerSweepHistoryDays = 30 }, 30d, v => v.LedgerSweepHistoryDays = 7, 7d, s => s.LedgerSweepHistoryDays),
        Case("daemonRestartSeconds", s => s with { DaemonRestartSeconds = 15 }, 15d, v => v.DaemonRestartSeconds = 30, 30d, s => s.DaemonRestartSeconds),
        Case("daemonRestartMaxSeconds", s => s with { DaemonRestartMaxSeconds = 300 }, 300d, v => v.DaemonRestartMaxSeconds = 600, 600d, s => s.DaemonRestartMaxSeconds),
        // The live-dialed intervals and caps (M.ORCH-T1595)
        Case("reapEverySeconds", s => s with { ReapEverySeconds = 60 }, 60d, v => v.ReapEverySeconds = 120, 120d, s => s.ReapEverySeconds),
        Case("reapMaxHandles", s => s with { ReapMaxHandles = 50_000 }, 50_000, v => v.ReapMaxHandles = 80_000, 80_000, s => s.ReapMaxHandles),
        Case("reapSearchMaxMinutes", s => s with { ReapSearchMaxMinutes = 30 }, 30d, v => v.ReapSearchMaxMinutes = 45, 45d, s => s.ReapSearchMaxMinutes),
        Case("termHostCleanupMinutes", s => s with { TermHostCleanupMinutes = 30 }, 30d, v => v.TermHostCleanupMinutes = 60, 60d, s => s.TermHostCleanupMinutes),
        Case("termHostCleanupRetryMinutes", s => s with { TermHostCleanupRetryMinutes = 5 }, 5d, v => v.TermHostCleanupRetryMinutes = 10, 10d, s => s.TermHostCleanupRetryMinutes),
        Case("cliMarksPruneHours", s => s with { CliMarksPruneHours = 24 }, 24d, v => v.CliMarksPruneHours = 12, 12d, s => s.CliMarksPruneHours),
        Case("sessionTempPruneMinutes", s => s with { SessionTempPruneMinutes = 10 }, 10d, v => v.SessionTempPruneMinutes = 20, 20d, s => s.SessionTempPruneMinutes),
        Case("livenessScanCacheSeconds", s => s with { LivenessScanCacheSeconds = 45 }, 45d, v => v.LivenessScanCacheSeconds = 90, 90d, s => s.LivenessScanCacheSeconds),
        Case("mirrorSeconds", s => s with { MirrorSeconds = 60 }, 60d, v => v.MirrorSeconds = 30, 30d, s => s.MirrorSeconds),
        Case("ticketsDbSyncMinutes", s => s with { TicketsDbSyncMinutes = 10 }, 10d, v => v.TicketsDbSyncMinutes = 15, 15d, s => s.TicketsDbSyncMinutes),
        Case("orchestratorDbSyncMinutes", s => s with { OrchestratorDbSyncMinutes = 10 }, 10d, v => v.OrchestratorDbSyncMinutes = 20, 20d, s => s.OrchestratorDbSyncMinutes),
        Case("healthSampleSeconds", s => s with { HealthSampleSeconds = 30 }, 30d, v => v.HealthSampleSeconds = 10, 10d, s => s.HealthSampleSeconds),
        Case("flowSampleMs", s => s with { FlowSampleMs = 500 }, 500, v => v.FlowSampleMs = 2000, 2000, s => s.FlowSampleMs),
        Case("flowHistoryMinutes", s => s with { FlowHistoryMinutes = 30 }, 30, v => v.FlowHistoryMinutes = 10, 10, s => s.FlowHistoryMinutes),
        Case("wallReadsPerSecond", s => s with { WallReadsPerSecond = 2 }, 2, v => v.WallReadsPerSecond = 8, 8, s => s.WallReadsPerSecond),
        Case("leakGrowthMbPerDay", s => s with { LeakGrowthMbPerDay = 200 }, 200d, v => v.LeakGrowthMbPerDay = 300, 300d, s => s.LeakGrowthMbPerDay),
        Case("leakGrowthHandlesPerDay", s => s with { LeakGrowthHandlesPerDay = 5000 }, 5000d, v => v.LeakGrowthHandlesPerDay = 8000, 8000d, s => s.LeakGrowthHandlesPerDay),
        Case("pagefileCheckHours", s => s with { PagefileCheckHours = 24 }, 24d, v => v.PagefileCheckHours = 6, 6d, s => s.PagefileCheckHours),
        Case("healthRamDegradedGb", s => s with { HealthRamDegradedGb = 4 }, 4d, v => v.HealthRamDegradedGb = 6, 6d, s => s.HealthRamDegradedGb),
        Case("healthRamUnhealthyGb", s => s with { HealthRamUnhealthyGb = 2 }, 2d, v => v.HealthRamUnhealthyGb = 1.5, 1.5, s => s.HealthRamUnhealthyGb),
        Case("healthCommitDegradedPercent", s => s with { HealthCommitDegradedPercent = 80 }, 80d, v => v.HealthCommitDegradedPercent = 75, 75d, s => s.HealthCommitDegradedPercent),
        Case("healthCommitUnhealthyPercent", s => s with { HealthCommitUnhealthyPercent = 90 }, 90d, v => v.HealthCommitUnhealthyPercent = 92, 92d, s => s.HealthCommitUnhealthyPercent),
        Case("healthDiskFreeDegradedGb", s => s with { HealthDiskFreeDegradedGb = 20 }, 20d, v => v.HealthDiskFreeDegradedGb = 50, 50d, s => s.HealthDiskFreeDegradedGb),
        Case("healthDiskFreeUnhealthyGb", s => s with { HealthDiskFreeUnhealthyGb = 5 }, 5d, v => v.HealthDiskFreeUnhealthyGb = 10, 10d, s => s.HealthDiskFreeUnhealthyGb),
        Case("healthLinkLatencyDegradedMs", s => s with { HealthLinkLatencyDegradedMs = 1000 }, 1000d, v => v.HealthLinkLatencyDegradedMs = 500, 500d, s => s.HealthLinkLatencyDegradedMs),
        Case("healthLinkLatencyUnhealthyMs", s => s with { HealthLinkLatencyUnhealthyMs = 5000 }, 5000d, v => v.HealthLinkLatencyUnhealthyMs = 3000, 3000d, s => s.HealthLinkLatencyUnhealthyMs),
        Case("healthLearnPercentile", s => s with { HealthLearnPercentile = 95 }, 95d, v => v.HealthLearnPercentile = 80, 80d, s => s.HealthLearnPercentile),
        Case("healthLearnChangesKept", s => s with { HealthLearnChangesKept = 50 }, 50, v => v.HealthLearnChangesKept = 500, 500, s => s.HealthLearnChangesKept),
        Case("healthTickDegradedSeconds", s => s with { HealthTickDegradedSeconds = 30 }, 30d, v => v.HealthTickDegradedSeconds = 45, 45d, s => s.HealthTickDegradedSeconds),
        Case("healthTickUnhealthySeconds", s => s with { HealthTickUnhealthySeconds = 240 }, 240d, v => v.HealthTickUnhealthySeconds = 300, 300d, s => s.HealthTickUnhealthySeconds),
        Case("busyCountRefreshSeconds", s => s with { BusyCountRefreshSeconds = 5 }, 5d, v => v.BusyCountRefreshSeconds = 10, 10d, s => s.BusyCountRefreshSeconds),
        Case("healthLearn", s => s with { HealthLearn = false }, false, v => v.HealthLearn = true, true, s => s.HealthLearn),
        Case("healthLearnMinSamples", s => s with { HealthLearnMinSamples = 30 }, 30, v => v.HealthLearnMinSamples = 90, 90, s => s.HealthLearnMinSamples),
        Case("healthLearnMarginPercent", s => s with { HealthLearnMarginPercent = 10 }, 10d, v => v.HealthLearnMarginPercent = 2, 2d, s => s.HealthLearnMarginPercent),
        Case("healthRamLearnFloorGb", s => s with { HealthRamLearnFloorGb = 2 }, 2d, v => v.HealthRamLearnFloorGb = 3, 3d, s => s.HealthRamLearnFloorGb),
        Case("healthCommitLearnCeilingPercent", s => s with { HealthCommitLearnCeilingPercent = 95 }, 95d, v => v.HealthCommitLearnCeilingPercent = 98, 98d, s => s.HealthCommitLearnCeilingPercent),
        Case("healthDiskFreeLearnFloorGb", s => s with { HealthDiskFreeLearnFloorGb = 4 }, 4d, v => v.HealthDiskFreeLearnFloorGb = 6, 6d, s => s.HealthDiskFreeLearnFloorGb),
        Case("healthLinkLatencyLearnCeilingMs", s => s with { HealthLinkLatencyLearnCeilingMs = 10000 }, 10000d, v => v.HealthLinkLatencyLearnCeilingMs = 20000, 20000d, s => s.HealthLinkLatencyLearnCeilingMs),
        Case("healthProbeMachineSeconds", s => s with { HealthProbeMachineSeconds = 60 }, 60d, v => v.HealthProbeMachineSeconds = 15, 15d, s => s.HealthProbeMachineSeconds),
        Case("healthProbeLinksSeconds", s => s with { HealthProbeLinksSeconds = 60 }, 60d, v => v.HealthProbeLinksSeconds = 15, 15d, s => s.HealthProbeLinksSeconds),
        Case("healthAlerts", s => s with { HealthAlerts = false }, false, v => v.HealthAlerts = true, true, s => s.HealthAlerts),
        Case("healthFailureThreshold", s => s with { HealthFailureThreshold = 3 }, 3, v => v.HealthFailureThreshold = 4, 4, s => s.HealthFailureThreshold),
        Case("healthSuccessThreshold", s => s with { HealthSuccessThreshold = 2 }, 2, v => v.HealthSuccessThreshold = 3, 3, s => s.HealthSuccessThreshold),
        Case("logPruneMinutes", s => s with { LogPruneMinutes = 60 }, 60d, v => v.LogPruneMinutes = 30, 30d, s => s.LogPruneMinutes),
        Case("diskCleanupEveryMinutes", s => s with { DiskCleanupEveryMinutes = 5 }, 5d, v => v.DiskCleanupEveryMinutes = 15, 15d, s => s.DiskCleanupEveryMinutes),
        Case("gitHubIntakeMinutes", s => s with { GitHubIntakeMinutes = 60 }, 60d, v => v.GitHubIntakeMinutes = 120, 120d, s => s.GitHubIntakeMinutes),
        Case("memorySampleSeconds", s => s with { MemorySampleSeconds = 5 }, 5d, v => v.MemorySampleSeconds = 10, 10d, s => s.MemorySampleSeconds),
        Case("memorySettleSeconds", s => s with { MemorySettleSeconds = 60 }, 60d, v => v.MemorySettleSeconds = 90, 90d, s => s.MemorySettleSeconds),
        Case("dashboardPollSeconds", s => s with { DashboardPollSeconds = 5 }, 5d, v => v.DashboardPollSeconds = 10, 10d, s => s.DashboardPollSeconds),
        Case("dashboardHiddenPollSeconds", s => s with { DashboardHiddenPollSeconds = 60 }, 60d, v => v.DashboardHiddenPollSeconds = 120, 120d, s => s.DashboardHiddenPollSeconds),
        Case("dashboardHiddenHolderPollSeconds", s => s with { DashboardHiddenHolderPollSeconds = 15 }, 15d, v => v.DashboardHiddenHolderPollSeconds = 20, 20d,
            s => s.DashboardHiddenHolderPollSeconds),
        Case("termResyncSeconds", s => s with { TermResyncSeconds = 45 }, 45d, v => v.TermResyncSeconds = 90, 90d, s => s.TermResyncSeconds),
        Case("launcherRespawnSeconds", s => s with { LauncherRespawnSeconds = 30 }, 30d, v => v.LauncherRespawnSeconds = 60, 60d, s => s.LauncherRespawnSeconds),
        Case("elevatedTermWaitSeconds", s => s with { ElevatedTermWaitSeconds = 90 }, 90d, v => v.ElevatedTermWaitSeconds = 300, 300d, s => s.ElevatedTermWaitSeconds),
        Case("meterStatesSeconds", s => s with { MeterStatesSeconds = 30 }, 30d, v => v.MeterStatesSeconds = 15, 15d, s => s.MeterStatesSeconds),
        Case("uiStallLogMs", s => s with { UiStallLogMs = 100 }, 100d, v => v.UiStallLogMs = 250, 250d, s => s.UiStallLogMs),
        Case("uiApplySliceMs", s => s with { UiApplySliceMs = 16 }, 16d, v => v.UiApplySliceMs = 8, 8d, s => s.UiApplySliceMs),
        Case("maxToasts", s => s with { MaxToasts = 4 }, 4, v => v.MaxToasts = 8, 8, s => s.MaxToasts),
        Case("maxNotices", s => s with { MaxNotices = 50 }, 50, v => v.MaxNotices = 25, 25, s => s.MaxNotices),
        // The rest of the sweep (M.ORCH-T1624)
        Case("mainTestsEnabled", s => s with { MainTestsEnabled = true }, true, v => v.MainTestsEnabled = false, false, s => s.MainTestsEnabled),
        Case("mainTestsLockRetries", s => s with { MainTestsLockRetries = 2 }, 2d, v => v.MainTestsLockRetries = 4, 4d, s => s.MainTestsLockRetries),
        Case("mainTestsLockRetrySeconds", s => s with { MainTestsLockRetrySeconds = 30 }, 30d, v => v.MainTestsLockRetrySeconds = 10, 10d, s => s.MainTestsLockRetrySeconds),
        Case("mainTestsTimeoutMinutes", s => s with { MainTestsTimeoutMinutes = 90 }, 90d, v => v.MainTestsTimeoutMinutes = 45, 45d, s => s.MainTestsTimeoutMinutes),
        Case("mainTestsMemoryCeilingGb", s => s with { MainTestsMemoryCeilingGb = 16 }, 16d, v => v.MainTestsMemoryCeilingGb = 8, 8d, s => s.MainTestsMemoryCeilingGb),
        Case("mainTestsMemorySampleSeconds", s => s with { MainTestsMemorySampleSeconds = 5 }, 5d, v => v.MainTestsMemorySampleSeconds = 10, 10d, s => s.MainTestsMemorySampleSeconds),
        Case("mainBisectMaxSteps", s => s with { MainBisectMaxSteps = 8 }, 8d, v => v.MainBisectMaxSteps = 0, 0d, s => s.MainBisectMaxSteps),
        Case("mainBisectTimeoutMinutes", s => s with { MainBisectTimeoutMinutes = 240 }, 240d, v => v.MainBisectTimeoutMinutes = 60, 60d, s => s.MainBisectTimeoutMinutes),
        Case("branchTestsMemoryWaitMinutes", s => s with { BranchTestsMemoryWaitMinutes = 30 }, 30d, v => v.BranchTestsMemoryWaitMinutes = 5, 5d, s => s.BranchTestsMemoryWaitMinutes),
        Case("branchTestsDiskWaitMinutes", s => s with { BranchTestsDiskWaitMinutes = 30 }, 30d, v => v.BranchTestsDiskWaitMinutes = 5, 5d, s => s.BranchTestsDiskWaitMinutes),
        Case("testTermHostSweepMinutes", s => s with { TestTermHostSweepMinutes = 5 }, 5d, v => v.TestTermHostSweepMinutes = 10, 10d, s => s.TestTermHostSweepMinutes),
        Case("orgReachSpacingMinutes", s => s with { OrgReachSpacingMinutes = 5 }, 5d, v => v.OrgReachSpacingMinutes = 15, 15d, s => s.OrgReachSpacingMinutes),
        Case("apiCostReadMinutes", s => s with { ApiCostReadMinutes = 15 }, 15d, v => v.ApiCostReadMinutes = 60, 60d, s => s.ApiCostReadMinutes),
        Case("utilizationMinSpacingSeconds", s => s with { UtilizationMinSpacingSeconds = 60 }, 60d, v => v.UtilizationMinSpacingSeconds = 30, 30d,
            s => s.UtilizationMinSpacingSeconds),
        Case("snapshotPartKeepSeconds", s => s with { SnapshotPartKeepSeconds = 300 }, 300, v => v.SnapshotPartKeepSeconds = 60, 60, s => s.SnapshotPartKeepSeconds),
        Case("syncTimeoutSeconds", s => s with { SyncTimeoutSeconds = 120 }, 120d, v => v.SyncTimeoutSeconds = 300, 300d, s => s.SyncTimeoutSeconds),
        Case("refreshMinGapSeconds", s => s with { RefreshMinGapSeconds = 10 }, 10d, v => v.RefreshMinGapSeconds = 5, 5d, s => s.RefreshMinGapSeconds),
        // Assigned branches' tasks and their feature test gate (M.ORCH-T2397/M.ORCH-T2398)
        Case("assignedDispatchEnabled", s => s with { AssignedDispatchEnabled = false }, false, v => v.AssignedDispatchEnabled = true, true, s => s.AssignedDispatchEnabled),
        Case("assignedDispatchMaxPerLogin", s => s with { AssignedDispatchMaxPerLogin = 10 }, 10d, v => v.AssignedDispatchMaxPerLogin = 4, 4d, s => s.AssignedDispatchMaxPerLogin),
        Case("assignedDispatchCheckSeconds", s => s with { AssignedDispatchCheckSeconds = 60 }, 60d, v => v.AssignedDispatchCheckSeconds = 30, 30d, s => s.AssignedDispatchCheckSeconds),
        Case("featureGateCheckSeconds", s => s with { FeatureGateCheckSeconds = 60 }, 60d, v => v.FeatureGateCheckSeconds = 30, 30d, s => s.FeatureGateCheckSeconds),
        Case("featureGateTimeoutMinutes", s => s with { FeatureGateTimeoutMinutes = 90 }, 90d, v => v.FeatureGateTimeoutMinutes = 45, 45d, s => s.FeatureGateTimeoutMinutes),
        Case("ticketFeedPollSeconds", s => s with { TicketFeedPollSeconds = 3 }, 3, v => v.TicketFeedPollSeconds = 10, 10, s => s.TicketFeedPollSeconds),
        // The remote host's work-branch builds (M.ORCH-T1501)
        Case("remoteBranchBuilds", s => s with { RemoteBranchBuilds = true }, true, v => v.RemoteBranchBuilds = false, false, s => s.RemoteBranchBuilds),
        Case("branchBuildsMaxRunning", s => s with { BranchBuildsMaxRunning = 2 }, 2d, v => v.BranchBuildsMaxRunning = 4, 4d, s => s.BranchBuildsMaxRunning),
        Case("branchBuildsTimeoutMinutes", s => s with { BranchBuildsTimeoutMinutes = 30 }, 30d, v => v.BranchBuildsTimeoutMinutes = 45, 45d, s => s.BranchBuildsTimeoutMinutes),
        Case("branchBuildsCheckSeconds", s => s with { BranchBuildsCheckSeconds = 60 }, 60d, v => v.BranchBuildsCheckSeconds = 120, 120d, s => s.BranchBuildsCheckSeconds),
        // The client's fetch of the host's ready-to-test queue (M.ORCH-T1634)
        Case("branchQueueFetchMinutes", s => s with { BranchQueueFetchMinutes = 10 }, 10d, v => v.BranchQueueFetchMinutes = 30, 30d, s => s.BranchQueueFetchMinutes),
        Case("tabBlinkMinSpacingMs", s => s with { TabBlinkMinSpacingMs = 320 }, 320d, v => v.TabBlinkMinSpacingMs = 500, 500d, s => s.TabBlinkMinSpacingMs),
        Case("projectsRefreshMinutes", s => s with { ProjectsRefreshMinutes = 10 }, 10d, v => v.ProjectsRefreshMinutes = 30, 30d, s => s.ProjectsRefreshMinutes),
        Case("projectChangesRefreshSeconds", s => s with { ProjectChangesRefreshSeconds = 30 }, 30d, v => v.ProjectChangesRefreshSeconds = 60, 60d,
            s => s.ProjectChangesRefreshSeconds),
        Case("closedTicketsReadSeconds", s => s with { ClosedTicketsReadSeconds = 60 }, 60d, v => v.ClosedTicketsReadSeconds = 120, 120d, s => s.ClosedTicketsReadSeconds),
        Case("closedTicketsReadLiveMinutes", s => s with { ClosedTicketsReadLiveMinutes = 15 }, 15d, v => v.ClosedTicketsReadLiveMinutes = 30, 30d,
            s => s.ClosedTicketsReadLiveMinutes),
        // The host's connected-members window (hub phase 1, M.ORCH-T1640)
        Case("memberConnectedMinutes", s => s with { MemberConnectedMinutes = 3 }, 3d, v => v.MemberConnectedMinutes = 10, 10d, s => s.MemberConnectedMinutes),
        // Hub phase 2 (M.ORCH-T1641): members' own CLIs on the host, isolation, consent
        Case("hubMemberSessions", s => s with { HubMemberSessions = true }, true, v => v.HubMemberSessions = false, false, s => s.HubMemberSessions),
        Case("hubTrustedOrg", s => s with { HubTrustedOrg = true }, true, v => v.HubTrustedOrg = false, false, s => s.HubTrustedOrg),
        Case("hubMemberWindowsUsers", s => s with { HubMemberWindowsUsers = true }, true, v => v.HubMemberWindowsUsers = false, false, s => s.HubMemberWindowsUsers),
        Case("hubConsentSeconds", s => s with { HubConsentSeconds = 30 }, 30d, v => v.HubConsentSeconds = 60, 60d, s => s.HubConsentSeconds),
        // Hub phase 2b (M.ORCH-T1667): the wait for a member's CLI started under their own Windows account
        Case("hubMemberStartWaitSeconds", s => s with { HubMemberStartWaitSeconds = 15 }, 15d, v => v.HubMemberStartWaitSeconds = 30, 30d,
            s => s.HubMemberStartWaitSeconds),
        Case("hubConsentPollSeconds", s => s with { HubConsentPollSeconds = 5 }, 5d, v => v.HubConsentPollSeconds = 10, 10d, s => s.HubConsentPollSeconds),
        Case("auditEveryHours", s => s with { AuditEveryHours = 0 }, 0, v => v.AuditEveryHours = 6, 6, s => s.AuditEveryHours),
        Case("groomAfterDays", s => s with { GroomAfterDays = 14 }, 14, v => v.GroomAfterDays = 60, 60, s => s.GroomAfterDays),
        Case("logKeepDays", s => s with { LogKeepDays = 90 }, 90, v => v.LogKeepDays = 14, 14, s => s.LogKeepDays),
        Case("termLogKeepDays", s => s with { TermLogKeepDays = 3 }, 3, v => v.TermLogKeepDays = 0, 0, s => s.TermLogKeepDays),
        // Growth caps (M.ORCH-T1681): disk-cleanup.log rotation, database age-prune and VACUUM, transcript retention
        Case("diskCleanupLogMaxKb", s => s with { DiskCleanupLogMaxKb = 2048 }, 2048, v => v.DiskCleanupLogMaxKb = 0, 0, s => s.DiskCleanupLogMaxKb),
        Case("diskCleanupLogKeep", s => s with { DiskCleanupLogKeep = 5 }, 5, v => v.DiskCleanupLogKeep = 2, 2, s => s.DiskCleanupLogKeep),
        Case("dbMaintenanceHours", s => s with { DbMaintenanceHours = 12 }, 12d, v => v.DbMaintenanceHours = 48, 48d, s => s.DbMaintenanceHours),
        Case("dbEventKeepDays", s => s with { DbEventKeepDays = 30 }, 30, v => v.DbEventKeepDays = 0, 0, s => s.DbEventKeepDays),
        Case("dbHistoryKeepDays", s => s with { DbHistoryKeepDays = 730 }, 730, v => v.DbHistoryKeepDays = 365, 365, s => s.DbHistoryKeepDays),
        Case("dbVacuumMinFreePercent", s => s with { DbVacuumMinFreePercent = 10 }, 10d, v => v.DbVacuumMinFreePercent = 25, 25d, s => s.DbVacuumMinFreePercent),
        Case("transcriptKeepDays", s => s with { TranscriptKeepDays = 90 }, 90, v => v.TranscriptKeepDays = 0, 0, s => s.TranscriptKeepDays),
        Case("stopHookBudgetSeconds", s => s with { StopHookBudgetSeconds = 30 }, 30, v => v.StopHookBudgetSeconds = 20, 20, s => s.StopHookBudgetSeconds),
        Case("maxHoldSeconds", s => s with { MaxHoldSeconds = 200 }, 200, v => v.MaxHoldSeconds = 120, 120, s => s.MaxHoldSeconds),
        Case("statusLineRefreshSeconds", s => s with { StatusLineRefreshSeconds = 30 }, 30, v => v.StatusLineRefreshSeconds = 120, 120, s => s.StatusLineRefreshSeconds),
        Case("stopLatchFallbackSeconds", s => s with { StopLatchFallbackSeconds = 900 }, 900, v => v.StopLatchFallbackSeconds = 300, 300, s => s.StopLatchFallbackSeconds),
        Case("slotLifeSeconds", s => s with { SlotLifeSeconds = 240 }, 240, v => v.SlotLifeSeconds = 60, 60, s => s.SlotLifeSeconds),
        Case("wantLifeSeconds", s => s with { WantLifeSeconds = 40 }, 40, v => v.WantLifeSeconds = 15, 15, s => s.WantLifeSeconds),
        Case("fallbackViewerCheckSeconds", s => s with { FallbackViewerCheckSeconds = 2 }, 2, v => v.FallbackViewerCheckSeconds = 3, 3, s => s.FallbackViewerCheckSeconds),
        Case("fallbackViewerUpBackstopSeconds", s => s with { FallbackViewerUpBackstopSeconds = 6 }, 6, v => v.FallbackViewerUpBackstopSeconds = 2, 2, s => s.FallbackViewerUpBackstopSeconds),
        Case("fallbackViewerLaunchGraceSeconds", s => s with { FallbackViewerLaunchGraceSeconds = 21 }, 21, v => v.FallbackViewerLaunchGraceSeconds = 6, 6, s => s.FallbackViewerLaunchGraceSeconds),
        Case("fallbackViewerMaxCrashes", s => s with { FallbackViewerMaxCrashes = 7 }, 7, v => v.FallbackViewerMaxCrashes = 2, 2, s => s.FallbackViewerMaxCrashes),
        Case("fallbackViewerMaxCrashDelaySeconds", s => s with { FallbackViewerMaxCrashDelaySeconds = 61 }, 61, v => v.FallbackViewerMaxCrashDelaySeconds = 3, 3, s => s.FallbackViewerMaxCrashDelaySeconds),
        Case("fallbackViewerStableRunSeconds", s => s with { FallbackViewerStableRunSeconds = 121 }, 121, v => v.FallbackViewerStableRunSeconds = 11, 11, s => s.FallbackViewerStableRunSeconds),
        Case("termSendKeysTimeoutSeconds", s => s with { TermSendKeysTimeoutSeconds = 6 }, 6, v => v.TermSendKeysTimeoutSeconds = 2, 2, s => s.TermSendKeysTimeoutSeconds),
        Case("termSendKeysTrailingFrameMs", s => s with { TermSendKeysTrailingFrameMs = 301 }, 301, v => v.TermSendKeysTrailingFrameMs = 51, 51, s => s.TermSendKeysTrailingFrameMs),
        Case("termSessionStillUpSeconds", s => s with { TermSessionStillUpSeconds = 6 }, 6, v => v.TermSessionStillUpSeconds = 2, 2, s => s.TermSessionStillUpSeconds),
        Case("termSessionPollSeconds", s => s with { TermSessionPollSeconds = 2 }, 2, v => v.TermSessionPollSeconds = 3, 3, s => s.TermSessionPollSeconds),
        Case("termLauncherRegisterWaitSeconds", s => s with { TermLauncherRegisterWaitSeconds = 6 }, 6, v => v.TermLauncherRegisterWaitSeconds = 2, 2, s => s.TermLauncherRegisterWaitSeconds),
        Case("gatewayListSeconds", s => s with { GatewayListSeconds = 7 }, 7, v => v.GatewayListSeconds = 2, 2, s => s.GatewayListSeconds),
        Case("gatewayConnectSeconds", s => s with { GatewayConnectSeconds = 11 }, 11, v => v.GatewayConnectSeconds = 2, 2, s => s.GatewayConnectSeconds),
        Case("gatewayMintMinutes", s => s with { GatewayMintMinutes = 59 }, 59, v => v.GatewayMintMinutes = 2, 2, s => s.GatewayMintMinutes),
        Case("gatewayTicketsMinutes", s => s with { GatewayTicketsMinutes = 5 }, 5, v => v.GatewayTicketsMinutes = 2, 2, s => s.GatewayTicketsMinutes),
        Case("gatewayFirstRetryMinutes", s => s with { GatewayFirstRetryMinutes = 2 }, 2, v => v.GatewayFirstRetryMinutes = 3, 3, s => s.GatewayFirstRetryMinutes),
        Case("gatewayMaxRetryMinutes", s => s with { GatewayMaxRetryMinutes = 31 }, 31, v => v.GatewayMaxRetryMinutes = 2, 2, s => s.GatewayMaxRetryMinutes),
        Case("gatewayHealthyMinutes", s => s with { GatewayHealthyMinutes = 11 }, 11, v => v.GatewayHealthyMinutes = 2, 2, s => s.GatewayHealthyMinutes),
        Case("backgroundJobStartedBeforeSeconds", s => s with { BackgroundJobStartedBeforeSeconds = 301 }, 301, v => v.BackgroundJobStartedBeforeSeconds = 11, 11, s => s.BackgroundJobStartedBeforeSeconds),
        Case("backgroundJobStartedAfterSeconds", s => s with { BackgroundJobStartedAfterSeconds = 11 }, 11, v => v.BackgroundJobStartedAfterSeconds = 2, 2, s => s.BackgroundJobStartedAfterSeconds),
        Case("backgroundJobMarkLifeHours", s => s with { BackgroundJobMarkLifeHours = 49 }, 49, v => v.BackgroundJobMarkLifeHours = 2, 2, s => s.BackgroundJobMarkLifeHours),
        Case("subagentMarkLifeHours", s => s with { SubagentMarkLifeHours = 7 }, 7, v => v.SubagentMarkLifeHours = 2, 2, s => s.SubagentMarkLifeHours),
        Case("subagentIdleLifeMinutes", s => s with { SubagentIdleLifeMinutes = 21 }, 21, v => v.SubagentIdleLifeMinutes = 12, 12, s => s.SubagentIdleLifeMinutes),
        Case("termGrantDefaultInteractMinutes", s => s with { TermGrantDefaultInteractMinutes = 61 }, 61, v => v.TermGrantDefaultInteractMinutes = 2, 2, s => s.TermGrantDefaultInteractMinutes),
        Case("termGrantMaxForDays", s => s with { TermGrantMaxForDays = 31 }, 31, v => v.TermGrantMaxForDays = 2, 2, s => s.TermGrantMaxForDays),
        Case("projectCommitGitSeconds", s => s with { ProjectCommitGitSeconds = 121 }, 121, v => v.ProjectCommitGitSeconds = 11, 11, s => s.ProjectCommitGitSeconds),
        Case("machineSetupGitSeconds", s => s with { MachineSetupGitSeconds = 121 }, 121, v => v.MachineSetupGitSeconds = 11, 11, s => s.MachineSetupGitSeconds),
        Case("machineSetupDbBackMinutes", s => s with { MachineSetupDbBackMinutes = 11 }, 11, v => v.MachineSetupDbBackMinutes = 2, 2, s => s.MachineSetupDbBackMinutes),
        Case("machineSetupDbSyncMinutes", s => s with { MachineSetupDbSyncMinutes = 6 }, 6, v => v.MachineSetupDbSyncMinutes = 2, 2, s => s.MachineSetupDbSyncMinutes),
        Case("machineSetupNetshSeconds", s => s with { MachineSetupNetshSeconds = 21 }, 21, v => v.MachineSetupNetshSeconds = 6, 6, s => s.MachineSetupNetshSeconds),
        Case("sqlFreshnessWingetSeconds", s => s with { SqlFreshnessWingetSeconds = 181 }, 181, v => v.SqlFreshnessWingetSeconds = 11, 11, s => s.SqlFreshnessWingetSeconds),
        Case("sqlFreshnessGitSeconds", s => s with { SqlFreshnessGitSeconds = 121 }, 121, v => v.SqlFreshnessGitSeconds = 11, 11, s => s.SqlFreshnessGitSeconds),
        Case("gitHubIntake", s => s with { GitHubIntake = true }, true, v => v.GitHubIntake = false, false, s => s.GitHubIntake),
        Case("sqlFreshnessCheck", s => s with { SqlFreshnessCheck = true }, true, v => v.SqlFreshnessCheck = false, false, s => s.SqlFreshnessCheck),
        Case("sqlFreshnessCheckAt", s => s with { SqlFreshnessCheckAt = "05:30" }, "05:30", v => v.SqlFreshnessCheckAt = "03:15", "03:15", s => s.SqlFreshnessCheckAt),
        // Memory
        Case("memoryGuard", s => s with { MemoryGuard = false }, false, v => v.MemoryGuard = true, true, s => s.MemoryGuard),
        Case("heavyProcessLimit", s => s with { HeavyProcessLimit = 1 }, 1, v => v.HeavyProcessLimit = 2, 2, s => s.HeavyProcessLimit),
        Case("heavyProcessPatterns", s => s with { HeavyProcessPatterns = "[{\"regex\":\"a\"}]" }, "[{\"regex\":\"a\"}]", v => v.HeavyProcessPatterns = "[{\"regex\":\"b\"}]", "[{\"regex\":\"b\"}]", s => s.HeavyProcessPatterns),
        Case("heavyProcessGraceSeconds", s => s with { HeavyProcessGraceSeconds = 60 }, 60, v => v.HeavyProcessGraceSeconds = 90, 90, s => s.HeavyProcessGraceSeconds),
        Case("heavyProcessUnknownMaxSeconds", s => s with { HeavyProcessUnknownMaxSeconds = 900 }, 900, v => v.HeavyProcessUnknownMaxSeconds = 600, 600, s => s.HeavyProcessUnknownMaxSeconds),
        Case("heavyProcessSlackSeconds", s => s with { HeavyProcessSlackSeconds = 5 }, 5, v => v.HeavyProcessSlackSeconds = 10, 10, s => s.HeavyProcessSlackSeconds),
        Case("memoryGuardStartPercent", s => s with { MemoryGuardStartPercent = 90 }, 90d, v => v.MemoryGuardStartPercent = 85, 85d, s => s.MemoryGuardStartPercent),
        Case("memoryTightGb", s => s with { MemoryTightGb = 4 }, 4d, v => v.MemoryTightGb = 6, 6d, s => s.MemoryTightGb),
        Case("memoryCriticalGb", s => s with { MemoryCriticalGb = 2 }, 2d, v => v.MemoryCriticalGb = 1.5, 1.5, s => s.MemoryCriticalGb),
        Case("memoryEmergencyGb", s => s with { MemoryEmergencyGb = 1 }, 1d, v => v.MemoryEmergencyGb = 0.5, 0.5, s => s.MemoryEmergencyGb),
        Case("memoryPerSubagentGb", s => s with { MemoryPerSubagentGb = 1 }, 1d, v => v.MemoryPerSubagentGb = 2, 2d, s => s.MemoryPerSubagentGb),
        Case("memoryTightCommitPercent", s => s with { MemoryTightCommitPercent = 80 }, 80d, v => v.MemoryTightCommitPercent = 92, 92d, s => s.MemoryTightCommitPercent),
        Case("memoryCriticalCommitPercent", s => s with { MemoryCriticalCommitPercent = 88 }, 88d, v => v.MemoryCriticalCommitPercent = 94, 94d, s => s.MemoryCriticalCommitPercent),
        Case("memoryEmergencyCommitPercent", s => s with { MemoryEmergencyCommitPercent = 94 }, 94d, v => v.MemoryEmergencyCommitPercent = 96, 96d, s => s.MemoryEmergencyCommitPercent),
        Case("admissionCommitTightPercent", s => s with { AdmissionCommitTightPercent = 94 }, 94d, v => v.AdmissionCommitTightPercent = 93, 93d, s => s.AdmissionCommitTightPercent),
        Case("admissionCommitCriticalPercent", s => s with { AdmissionCommitCriticalPercent = 96 }, 96d, v => v.AdmissionCommitCriticalPercent = 95, 95d, s => s.AdmissionCommitCriticalPercent),
        Case("admissionCommitEmergencyPercent", s => s with { AdmissionCommitEmergencyPercent = 98 }, 98d, v => v.AdmissionCommitEmergencyPercent = 97, 97d, s => s.AdmissionCommitEmergencyPercent),
        Case("admissionHandleTightCount", s => s with { AdmissionHandleTightCount = 1_900_000 }, 1_900_000, v => v.AdmissionHandleTightCount = 1_800_000, 1_800_000, s => s.AdmissionHandleTightCount),
        Case("admissionHandleCriticalCount", s => s with { AdmissionHandleCriticalCount = 2_400_000 }, 2_400_000, v => v.AdmissionHandleCriticalCount = 2_300_000, 2_300_000, s => s.AdmissionHandleCriticalCount),
        Case("admissionHandleEmergencyCount", s => s with { AdmissionHandleEmergencyCount = 2_900_000 }, 2_900_000, v => v.AdmissionHandleEmergencyCount = 2_800_000, 2_800_000, s => s.AdmissionHandleEmergencyCount),
        Case("admissionResumeMarginHandles", s => s with { AdmissionResumeMarginHandles = 50_000 }, 50_000, v => v.AdmissionResumeMarginHandles = 75_000, 75_000, s => s.AdmissionResumeMarginHandles),
        Case("admissionPerSubagentCommitGb", s => s with { AdmissionPerSubagentCommitGb = 2 }, 2d, v => v.AdmissionPerSubagentCommitGb = 2.5, 2.5, s => s.AdmissionPerSubagentCommitGb),
        Case("admissionPerSubagentHandles", s => s with { AdmissionPerSubagentHandles = 30_000 }, 30_000, v => v.AdmissionPerSubagentHandles = 40_000, 40_000, s => s.AdmissionPerSubagentHandles),
        Case("agentCostLearn", s => s with { AgentCostLearn = false }, false, v => v.AgentCostLearn = true, true, s => s.AgentCostLearn),
        Case("agentCostLearnWeight", s => s with { AgentCostLearnWeight = 0.3 }, 0.3, v => v.AgentCostLearnWeight = 0.5, 0.5, s => s.AgentCostLearnWeight),
        Case("memoryPerSubagentMinGb", s => s with { MemoryPerSubagentMinGb = 0.5 }, 0.5, v => v.MemoryPerSubagentMinGb = 0.75, 0.75, s => s.MemoryPerSubagentMinGb),
        Case("memoryPerSubagentMaxGb", s => s with { MemoryPerSubagentMaxGb = 3 }, 3d, v => v.MemoryPerSubagentMaxGb = 5, 5d, s => s.MemoryPerSubagentMaxGb),
        Case("admissionPerSubagentCommitMinGb", s => s with { AdmissionPerSubagentCommitMinGb = 0.75 }, 0.75, v => v.AdmissionPerSubagentCommitMinGb = 1, 1d, s => s.AdmissionPerSubagentCommitMinGb),
        Case("admissionPerSubagentCommitMaxGb", s => s with { AdmissionPerSubagentCommitMaxGb = 5 }, 5d, v => v.AdmissionPerSubagentCommitMaxGb = 8, 8d, s => s.AdmissionPerSubagentCommitMaxGb),
        Case("admissionPerSubagentHandlesMin", s => s with { AdmissionPerSubagentHandlesMin = 3_000 }, 3_000, v => v.AdmissionPerSubagentHandlesMin = 4_000, 4_000, s => s.AdmissionPerSubagentHandlesMin),
        Case("admissionPerSubagentHandlesMax", s => s with { AdmissionPerSubagentHandlesMax = 80_000 }, 80_000, v => v.AdmissionPerSubagentHandlesMax = 90_000, 90_000, s => s.AdmissionPerSubagentHandlesMax),
        Case("memoryResumeMarginGb", s => s with { MemoryResumeMarginGb = 2 }, 2d, v => v.MemoryResumeMarginGb = 0.3, 0.3, s => s.MemoryResumeMarginGb),
        Case("memoryResumeMarginCommit", s => s with { MemoryResumeMarginCommit = 5 }, 5d, v => v.MemoryResumeMarginCommit = 2, 2d, s => s.MemoryResumeMarginCommit),
        Case("sqlServerMaxMemoryMb", s => s with { SqlServerMaxMemoryMb = 0 }, 0d, v => v.SqlServerMaxMemoryMb = 8192, 8192d, s => s.SqlServerMaxMemoryMb),
        // Dashboard
        Case("theme", s => s with { Theme = "Light" }, "Light", v => v.Theme = "Dark", "Dark", s => s.Theme),
        Case("font", s => s with { Font = "Outfit" }, "Outfit", v => v.Font = "Segoe UI", "Segoe UI", s => s.Font),
        Case("symbolTabLabels", s => s with { SymbolTabLabels = false }, false, v => v.SymbolTabLabels = true, true, s => s.SymbolTabLabels),
        Case("treeMenuLayout", s => s with { TreeMenuLayout = false }, false, v => v.TreeMenuLayout = true, true, s => s.TreeMenuLayout),
        Case("tabBlinkTokens", s => s with { TabBlinkTokens = 5000 }, 5000, v => v.TabBlinkTokens = 250, 250, s => s.TabBlinkTokens),
        Case("unitTokenBudget", s => s with { UnitTokenBudget = 120_000 }, 120_000, v => v.UnitTokenBudget = 40_000, 40_000, s => s.UnitTokenBudget),
        Case("excludeLauncherFromTeamWall", s => s with { ExcludeLauncherFromTeamWall = true }, true, v => v.ExcludeLauncherFromTeamWall = false, false,
            s => s.ExcludeLauncherFromTeamWall),
        Case("endedTabMinutes", s => s with { EndedTabMinutes = 60 }, 60d, v => v.EndedTabMinutes = 15, 15d, s => s.EndedTabMinutes),
        Case("hiddenRendererMinutes", s => s with { HiddenRendererMinutes = 10 }, 10d, v => v.HiddenRendererMinutes = 30, 30d, s => s.HiddenRendererMinutes),
        Case("parkIdleCliMinutes", s => s with { ParkIdleCliMinutes = 45 }, 45, v => v.ParkIdleCliMinutes = 0, 0, s => s.ParkIdleCliMinutes),
        Case("autoTabNameMinutes", s => s with { AutoTabNameMinutes = 5 }, 5d, v => v.AutoTabNameMinutes = 15, 15d, s => s.AutoTabNameMinutes),
        Case("autoTabNameMaxChars", s => s with { AutoTabNameMaxChars = 20 }, 20d, v => v.AutoTabNameMaxChars = 30, 30d, s => s.AutoTabNameMaxChars),
        Case("cliTooltipDelayMs", s => s with { CliTooltipDelayMs = 250 }, 250d, v => v.CliTooltipDelayMs = 0, 0d, s => s.CliTooltipDelayMs),
        Case("loginTreeGutterPx", s => s with { LoginTreeGutterPx = 6 }, 6d, v => v.LoginTreeGutterPx = 14, 14d, s => s.LoginTreeGutterPx),
        Case("firstLoadWaitSeconds", s => s with { FirstLoadWaitSeconds = 45 }, 45, v => v.FirstLoadWaitSeconds = 90, 90, s => s.FirstLoadWaitSeconds),
        Case("plansFolder", s => s with { PlansFolder = @"docs\ideas" }, @"docs\ideas", v => v.PlansFolder = @"notes\plans", @"notes\plans", s => s.PlansFolder),
        Case("planSummaryMaxChars", s => s with { PlanSummaryMaxChars = 200 }, 200, v => v.PlanSummaryMaxChars = 120, 120, s => s.PlanSummaryMaxChars),
        Case("planHeadKb", s => s with { PlanHeadKb = 8 }, 8, v => v.PlanHeadKb = 16, 16, s => s.PlanHeadKb),
        Case("testTermHostMaxMinutes", s => s with { TestTermHostMaxMinutes = 60 }, 60d, v => v.TestTermHostMaxMinutes = 30, 30d, s => s.TestTermHostMaxMinutes),
        Case("presumeBusyConfirmSeconds", s => s with { PresumeBusyConfirmSeconds = 12 }, 12d, v => v.PresumeBusyConfirmSeconds = 5, 5d, s => s.PresumeBusyConfirmSeconds),
        Case("presumeBusyMaxSeconds", s => s with { PresumeBusyMaxSeconds = 90 }, 90d, v => v.PresumeBusyMaxSeconds = 30, 30d, s => s.PresumeBusyMaxSeconds),
        Case("activityStaleMinutes", s => s with { ActivityStaleMinutes = 45 }, 45d, v => v.ActivityStaleMinutes = 10, 10d, s => s.ActivityStaleMinutes),
        Case("activityCoalesceSeconds", s => s with { ActivityCoalesceSeconds = 2 }, 2d, v => v.ActivityCoalesceSeconds = 1, 1d, s => s.ActivityCoalesceSeconds),
        Case("activityRescanSeconds", s => s with { ActivityRescanSeconds = 60 }, 60d, v => v.ActivityRescanSeconds = 15, 15d, s => s.ActivityRescanSeconds),
        Case("activityEndedMinutes", s => s with { ActivityEndedMinutes = 20 }, 20d, v => v.ActivityEndedMinutes = 5, 5d, s => s.ActivityEndedMinutes),
        Case("endedLauncherTabMinutes", s => s with { EndedLauncherTabMinutes = 0 }, 0d, v => v.EndedLauncherTabMinutes = 5, 5d, s => s.EndedLauncherTabMinutes),
        Case("autoOpenGeneralPrompts", s => s with { AutoOpenGeneralPrompts = true }, true, v => v.AutoOpenGeneralPrompts = false, false, s => s.AutoOpenGeneralPrompts),
        Case("confirmCliClose", s => s with { ConfirmCliClose = false }, false, v => v.ConfirmCliClose = true, true, s => s.ConfirmCliClose),
        Case("uiAutomation", s => s with { UiAutomation = false }, false, v => v.UiAutomation = true, true, s => s.UiAutomation),
        Case("timelapse", s => s with { Timelapse = false }, false, v => v.Timelapse = true, true, s => s.Timelapse),
        Case("timelapseFps", s => s with { TimelapseFps = 4 }, 4, v => v.TimelapseFps = 2, 2, s => s.TimelapseFps),
        Case("mirrorFontMinPt", s => s with { MirrorFontMinPt = 8 }, 8, v => v.MirrorFontMinPt = 5, 5, s => s.MirrorFontMinPt),
        Case("mirrorFontMaxPt", s => s with { MirrorFontMaxPt = 18 }, 18, v => v.MirrorFontMaxPt = 12, 12, s => s.MirrorFontMaxPt),
        Case("timelapseIntervalMinutes", s => s with { TimelapseIntervalMinutes = 30 }, 30d, v => v.TimelapseIntervalMinutes = 5, 5d, s => s.TimelapseIntervalMinutes),
        Case("renderRestartMax", s => s with { RenderRestartMax = 3 }, 3, v => v.RenderRestartMax = 5, 5, s => s.RenderRestartMax),
        Case("renderRestartWindowMinutes", s => s with { RenderRestartWindowMinutes = 60 }, 60d, v => v.RenderRestartWindowMinutes = 120, 120d, s => s.RenderRestartWindowMinutes),
        Case("renderRestartCommitWaitSeconds", s => s with { RenderRestartCommitWaitSeconds = 20 }, 20d, v => v.RenderRestartCommitWaitSeconds = 45, 45d, s => s.RenderRestartCommitWaitSeconds),
        Case("memberUntil", s => s with { MemberUntil = "old@mindattic.com=2026-12-01" }, "old@mindattic.com=2026-12-01",
            v => v.MemberUntil = "new@mindattic.com=2027-01-15T08:00;other@mindattic.com=2027-02-01", "new@mindattic.com=2027-01-15T08:00;other@mindattic.com=2027-02-01", s => s.MemberUntil),
        // Mesh and shared CLIs
        Case("inputHandoffSeconds", s => s with { InputHandoffSeconds = 12 }, 12, v => v.InputHandoffSeconds = 3, 3, s => s.InputHandoffSeconds),
        Case("claimLeaseMinutes", s => s with { ClaimLeaseMinutes = 20 }, 20, v => v.ClaimLeaseMinutes = 15, 15, s => s.ClaimLeaseMinutes),
        Case("claimOrphanGraceMinutes", s => s with { ClaimOrphanGraceMinutes = 45 }, 45, v => v.ClaimOrphanGraceMinutes = 60, 60, s => s.ClaimOrphanGraceMinutes),
        Case("claimStartGraceSeconds", s => s with { ClaimStartGraceSeconds = 120 }, 120, v => v.ClaimStartGraceSeconds = 600, 600, s => s.ClaimStartGraceSeconds),
        Case("meshConnectTimeoutSeconds", s => s with { MeshConnectTimeoutSeconds = 8 }, 8, v => v.MeshConnectTimeoutSeconds = 12, 12, s => s.MeshConnectTimeoutSeconds),
        Case("meshServerDownAlertMinutes", s => s with { MeshServerDownAlertMinutes = 20 }, 20, v => v.MeshServerDownAlertMinutes = 5, 5, s => s.MeshServerDownAlertMinutes),
        Case("meshLeaseProgressMinutes", s => s with { MeshLeaseProgressMinutes = 60 }, 60, v => v.MeshLeaseProgressMinutes = 30, 30, s => s.MeshLeaseProgressMinutes),
        Case("meshMaxLeaseHours", s => s with { MeshMaxLeaseHours = 24 }, 24, v => v.MeshMaxLeaseHours = 8, 8, s => s.MeshMaxLeaseHours),
        Case("meshServeWaitSeconds", s => s with { MeshServeWaitSeconds = 90 }, 90, v => v.MeshServeWaitSeconds = 45, 45, s => s.MeshServeWaitSeconds),
        Case("meshUiReplicaSync", s => s with { MeshUiReplicaSync = "peer" }, "peer", v => v.MeshUiReplicaSync = "sql", "sql", s => s.MeshUiReplicaSync),
        Case("meshUiDigestFanout", s => s with { MeshUiDigestFanout = 8 }, 8, v => v.MeshUiDigestFanout = 32, 32, s => s.MeshUiDigestFanout),
        Case("meshUiDigestLeafKeys", s => s with { MeshUiDigestLeafKeys = 16 }, 16, v => v.MeshUiDigestLeafKeys = 128, 128, s => s.MeshUiDigestLeafKeys),
        Case("meshInviteWaitSeconds", s => s with { MeshInviteWaitSeconds = 900 }, 900, v => v.MeshInviteWaitSeconds = 300, 300, s => s.MeshInviteWaitSeconds),
        Case("meshDeployParallel", s => s with { MeshDeployParallel = 8 }, 8, v => v.MeshDeployParallel = 2, 2, s => s.MeshDeployParallel),
        Case("meshDeployTimeoutMinutes", s => s with { MeshDeployTimeoutMinutes = 60 }, 60, v => v.MeshDeployTimeoutMinutes = 20, 20, s => s.MeshDeployTimeoutMinutes),
        Case("keepPreviousBuilds", s => s with { KeepPreviousBuilds = 5 }, 5, v => v.KeepPreviousBuilds = 1, 1, s => s.KeepPreviousBuilds),
        Case("meshDbCredentialChars", s => s with { MeshDbCredentialChars = 64 }, 64, v => v.MeshDbCredentialChars = 48, 48, s => s.MeshDbCredentialChars),
        Case("meshJoinNonceMinutes", s => s with { MeshJoinNonceMinutes = 15 }, 15, v => v.MeshJoinNonceMinutes = 20, 20, s => s.MeshJoinNonceMinutes),
        Case("meshClockOffsetAlertSeconds", s => s with { MeshClockOffsetAlertSeconds = 10 }, 10, v => v.MeshClockOffsetAlertSeconds = 3, 3, s => s.MeshClockOffsetAlertSeconds),
        Case("meshDoctorSlowConnectMilliseconds", s => s with { MeshDoctorSlowConnectMilliseconds = 2500 }, 2500, v => v.MeshDoctorSlowConnectMilliseconds = 800, 800, s => s.MeshDoctorSlowConnectMilliseconds),
        Case("meshDoctorIntervalMinutes", s => s with { MeshDoctorIntervalMinutes = 30 }, 30, v => v.MeshDoctorIntervalMinutes = 0, 0, s => s.MeshDoctorIntervalMinutes),
        Case("meshJoinTimeoutSeconds", s => s with { MeshJoinTimeoutSeconds = 40 }, 40, v => v.MeshJoinTimeoutSeconds = 25, 25, s => s.MeshJoinTimeoutSeconds),
        Case("releaseSmokeTimeoutSeconds", s => s with { ReleaseSmokeTimeoutSeconds = 120 }, 120, v => v.ReleaseSmokeTimeoutSeconds = 60, 60, s => s.ReleaseSmokeTimeoutSeconds),
        Case("meshHandshakeTimeoutSeconds", s => s with { MeshHandshakeTimeoutSeconds = 300 }, 300, v => v.MeshHandshakeTimeoutSeconds = 0, 0, s => s.MeshHandshakeTimeoutSeconds),
        Case("meshCaptureTimeoutSeconds", s => s with { MeshCaptureTimeoutSeconds = 60 }, 60, v => v.MeshCaptureTimeoutSeconds = 10, 10, s => s.MeshCaptureTimeoutSeconds),
        Case("meshStoreCutoverTimeoutSeconds", s => s with { MeshStoreCutoverTimeoutSeconds = 1800 }, 1800, v => v.MeshStoreCutoverTimeoutSeconds = 600, 600, s => s.MeshStoreCutoverTimeoutSeconds),
        Case("meshClaimRetries", s => s with { MeshClaimRetries = 4 }, 4, v => v.MeshClaimRetries = 1, 1, s => s.MeshClaimRetries),
        Case("meshPeerStaleSeconds", s => s with { MeshPeerStaleSeconds = 900 }, 900, v => v.MeshPeerStaleSeconds = 300, 300, s => s.MeshPeerStaleSeconds),
        Case("meshPairCheckSeconds", s => s with { MeshPairCheckSeconds = 600 }, 600, v => v.MeshPairCheckSeconds = 120, 120, s => s.MeshPairCheckSeconds),
        Case("meshPairYieldSeconds", s => s with { MeshPairYieldSeconds = 1200 }, 1200, v => v.MeshPairYieldSeconds = 600, 600, s => s.MeshPairYieldSeconds),
        Case("meshRepairMinutes", s => s with { MeshRepairMinutes = 45 }, 45, v => v.MeshRepairMinutes = 15, 15, s => s.MeshRepairMinutes),
        Case("meshPaceStaleSeconds", s => s with { MeshPaceStaleSeconds = 180 }, 180, v => v.MeshPaceStaleSeconds = 60, 60, s => s.MeshPaceStaleSeconds),
        Case("meshOfflinePaceMarginPercent", s => s with { MeshOfflinePaceMarginPercent = 5 }, 5, v => v.MeshOfflinePaceMarginPercent = 10, 10, s => s.MeshOfflinePaceMarginPercent),
        Case("meshOfflinePaceMarginMaxPercent", s => s with { MeshOfflinePaceMarginMaxPercent = 20 }, 20, v => v.MeshOfflinePaceMarginMaxPercent = 10, 10, s => s.MeshOfflinePaceMarginMaxPercent),
        Case("meshNodeColours", s => s with { MeshNodeColours = "omni=#FFB74D" }, "omni=#FFB74D", v => v.MeshNodeColours = "omni=#4FC3F7", "omni=#4FC3F7", s => s.MeshNodeColours),
        Case("meshHostBackupFolder", s => s with { MeshHostBackupFolder = @"E:\Backup" }, @"E:\Backup", v => v.MeshHostBackupFolder = @"F:\Backup", @"F:\Backup", s => s.MeshHostBackupFolder),
        Case("orchestratorRemoteDataPath", s => s with { OrchestratorRemoteDataPath = "/mnt/a" }, "/mnt/a", v => v.OrchestratorRemoteDataPath = "/mnt/b", "/mnt/b", s => s.OrchestratorRemoteDataPath),
        Case("orchestratorSqlConnectTimeoutSeconds", s => s with { OrchestratorSqlConnectTimeoutSeconds = 15 }, 15, v => v.OrchestratorSqlConnectTimeoutSeconds = 45, 45, s => s.OrchestratorSqlConnectTimeoutSeconds),
        Case("orchestratorSqlRetries", s => s with { OrchestratorSqlRetries = 4 }, 4, v => v.OrchestratorSqlRetries = 1, 1, s => s.OrchestratorSqlRetries),
        Case("meshBackupKeepDays", s => s with { MeshBackupKeepDays = 30 }, 30, v => v.MeshBackupKeepDays = 7, 7, s => s.MeshBackupKeepDays),
        Case("meshBackupSshTimeoutSeconds", s => s with { MeshBackupSshTimeoutSeconds = 600 }, 600, v => v.MeshBackupSshTimeoutSeconds = 90, 90, s => s.MeshBackupSshTimeoutSeconds),
        Case("meshDashboardReadSeconds", s => s with { MeshDashboardReadSeconds = 45 }, 45, v => v.MeshDashboardReadSeconds = 10, 10, s => s.MeshDashboardReadSeconds),
        Case("usersCredentialReadSeconds", s => s with { UsersCredentialReadSeconds = 120 }, 120, v => v.UsersCredentialReadSeconds = 30, 30, s => s.UsersCredentialReadSeconds),
        Case("meshAgentPublishSeconds", s => s with { MeshAgentPublishSeconds = 60 }, 60, v => v.MeshAgentPublishSeconds = 15, 15, s => s.MeshAgentPublishSeconds),
        Case("meshBuildReportSeconds", s => s with { MeshBuildReportSeconds = 120 }, 120, v => v.MeshBuildReportSeconds = 30, 30, s => s.MeshBuildReportSeconds),
        Case("meshResourcePublishSeconds", s => s with { MeshResourcePublishSeconds = 60 }, 60, v => v.MeshResourcePublishSeconds = 15, 15, s => s.MeshResourcePublishSeconds),
        Case("meshLanDiscovery", s => s with { MeshLanDiscovery = false }, false, v => v.MeshLanDiscovery = true, true, s => s.MeshLanDiscovery),
        Case("meshLanAnnounceSeconds", s => s with { MeshLanAnnounceSeconds = 10 }, 10, v => v.MeshLanAnnounceSeconds = 20, 20, s => s.MeshLanAnnounceSeconds),
        Case("meshChannelWindowKb", s => s with { MeshChannelWindowKb = 512 }, 512, v => v.MeshChannelWindowKb = 128, 128, s => s.MeshChannelWindowKb),
        Case("meshChannelMessageKb", s => s with { MeshChannelMessageKb = 4096 }, 4096, v => v.MeshChannelMessageKb = 1536, 1536, s => s.MeshChannelMessageKb),
        Case("meshChannelOpenSeconds", s => s with { MeshChannelOpenSeconds = 20 }, 20, v => v.MeshChannelOpenSeconds = 15, 15, s => s.MeshChannelOpenSeconds),
        Case("meshChannelsPerLink", s => s with { MeshChannelsPerLink = 512 }, 512, v => v.MeshChannelsPerLink = 128, 128, s => s.MeshChannelsPerLink),
        Case("meshFileChunkKb", s => s with { MeshFileChunkKb = 512 }, 512, v => v.MeshFileChunkKb = 256, 256, s => s.MeshFileChunkKb),
        Case("meshFileMaxMb", s => s with { MeshFileMaxMb = 2048 }, 2048, v => v.MeshFileMaxMb = 1024, 1024, s => s.MeshFileMaxMb),
        Case("meshFileStallSeconds", s => s with { MeshFileStallSeconds = 90 }, 90, v => v.MeshFileStallSeconds = 120, 120, s => s.MeshFileStallSeconds),
        Case("meshDeployMaxMb", s => s with { MeshDeployMaxMb = 2048 }, 2048, v => v.MeshDeployMaxMb = 1024, 1024, s => s.MeshDeployMaxMb),
        Case("meshQuicPort", s => s with { MeshQuicPort = 7500 }, 7500, v => v.MeshQuicPort = 7600, 7600, s => s.MeshQuicPort),
        Case("meshLinkIdleSeconds", s => s with { MeshLinkIdleSeconds = 60 }, 60, v => v.MeshLinkIdleSeconds = 45, 45, s => s.MeshLinkIdleSeconds),
        Case("meshLinkKeepAliveSeconds", s => s with { MeshLinkKeepAliveSeconds = 20 }, 20, v => v.MeshLinkKeepAliveSeconds = 15, 15, s => s.MeshLinkKeepAliveSeconds),
        Case("meshLinkHandshakeSeconds", s => s with { MeshLinkHandshakeSeconds = 20 }, 20, v => v.MeshLinkHandshakeSeconds = 15, 15, s => s.MeshLinkHandshakeSeconds),
        Case("meshLinkRetryMinMs", s => s with { MeshLinkRetryMinMs = 1000 }, 1000, v => v.MeshLinkRetryMinMs = 750, 750, s => s.MeshLinkRetryMinMs),
        Case("meshLinkRetryMaxSeconds", s => s with { MeshLinkRetryMaxSeconds = 60 }, 60, v => v.MeshLinkRetryMaxSeconds = 45, 45, s => s.MeshLinkRetryMaxSeconds),
        Case("meshPunchTimeoutSeconds", s => s with { MeshPunchTimeoutSeconds = 12 }, 12, v => v.MeshPunchTimeoutSeconds = 10, 10, s => s.MeshPunchTimeoutSeconds),
        Case("meshDirectRetrySeconds", s => s with { MeshDirectRetrySeconds = 90 }, 90, v => v.MeshDirectRetrySeconds = 120, 120, s => s.MeshDirectRetrySeconds),
        Case("meshPunchPort", s => s with { MeshPunchPort = 7500 }, 7500, v => v.MeshPunchPort = 7501, 7501, s => s.MeshPunchPort),
        Case("meshPunchProbeMs", s => s with { MeshPunchProbeMs = 300 }, 300, v => v.MeshPunchProbeMs = 250, 250, s => s.MeshPunchProbeMs),
        Case("meshRendezvous", s => s with { MeshRendezvous = "rdv.example.com" }, "rdv.example.com", v => v.MeshRendezvous = "rdv.example.com:7500", "rdv.example.com:7500", s => s.MeshRendezvous),
        Case("meshRendezvousPort", s => s with { MeshRendezvousPort = 7500 }, 7500, v => v.MeshRendezvousPort = 7501, 7501, s => s.MeshRendezvousPort),
        Case("meshRendezvousRegisterSeconds", s => s with { MeshRendezvousRegisterSeconds = 30 }, 30, v => v.MeshRendezvousRegisterSeconds = 40, 40, s => s.MeshRendezvousRegisterSeconds),
        Case("uiHostIdleExitMinutes", s => s with { UiHostIdleExitMinutes = 20 }, 20, v => v.UiHostIdleExitMinutes = 15, 15, s => s.UiHostIdleExitMinutes),
        Case("uiHostSliceCoalesceMs", s => s with { UiHostSliceCoalesceMs = 50 }, 50, v => v.UiHostSliceCoalesceMs = 20, 20, s => s.UiHostSliceCoalesceMs),
        Case("meshMailRelaySeconds", s => s with { MeshMailRelaySeconds = 30 }, 30, v => v.MeshMailRelaySeconds = 10, 10, s => s.MeshMailRelaySeconds),
        Case("meshMailWaitPollSeconds", s => s with { MeshMailWaitPollSeconds = 5 }, 5, v => v.MeshMailWaitPollSeconds = 3, 3, s => s.MeshMailWaitPollSeconds),
        Case("meshMirrorStaleSeconds", s => s with { MeshMirrorStaleSeconds = 300 }, 300, v => v.MeshMirrorStaleSeconds = 60, 60, s => s.MeshMirrorStaleSeconds),
        Case("meshPokeTimeoutSeconds", s => s with { MeshPokeTimeoutSeconds = 10 }, 10, v => v.MeshPokeTimeoutSeconds = 5, 5, s => s.MeshPokeTimeoutSeconds),
        Case("meshPokeDebounceMs", s => s with { MeshPokeDebounceMs = 2000 }, 2000, v => v.MeshPokeDebounceMs = 500, 500, s => s.MeshPokeDebounceMs),
        Case("meshUiOpsSeenDays", s => s with { MeshUiOpsSeenDays = 14 }, 14, v => v.MeshUiOpsSeenDays = 3, 3, s => s.MeshUiOpsSeenDays),
        Case("meshUiPokeCoalesceMs", s => s with { MeshUiPokeCoalesceMs = 200 }, 200, v => v.MeshUiPokeCoalesceMs = 20, 20, s => s.MeshUiPokeCoalesceMs),
        Case("meshUiOutboxBackoffMs", s => s with { MeshUiOutboxBackoffMs = 1000 }, 1000, v => v.MeshUiOutboxBackoffMs = 250, 250, s => s.MeshUiOutboxBackoffMs),
        Case("meshUiOutboxBackoffMaxMs", s => s with { MeshUiOutboxBackoffMaxMs = 60000 }, 60000, v => v.MeshUiOutboxBackoffMaxMs = 10000, 10000, s => s.MeshUiOutboxBackoffMaxMs),
        Case("promptQueueSettleSeconds", s => s with { PromptQueueSettleSeconds = 5 }, 5, v => v.PromptQueueSettleSeconds = 10, 10, s => s.PromptQueueSettleSeconds),
        Case("promptImageMaxKB", s => s with { PromptImageMaxKB = 2048 }, 2048, v => v.PromptImageMaxKB = 4096, 4096, s => s.PromptImageMaxKB),
        Case("cloneTimeoutSeconds", s => s with { CloneTimeoutSeconds = 900 }, 900, v => v.CloneTimeoutSeconds = 1200, 1200, s => s.CloneTimeoutSeconds),
        Case("promptImageChipTimeoutMs", s => s with { PromptImageChipTimeoutMs = 1500 }, 1500, v => v.PromptImageChipTimeoutMs = 5000, 5000, s => s.PromptImageChipTimeoutMs),
        Case("promptImageReplay", s => s with { PromptImageReplay = false }, false, v => v.PromptImageReplay = true, true, s => s.PromptImageReplay),
        Case("cliWindows", s => s with { CliWindows = true }, true, v => v.CliWindows = false, false, s => s.CliWindows),
        Case("meshMirrorPeerTabs", s => s with { MeshMirrorPeerTabs = false }, false, v => v.MeshMirrorPeerTabs = true, true, s => s.MeshMirrorPeerTabs),
        Case("meshMirrorRetrySeconds", s => s with { MeshMirrorRetrySeconds = 60 }, 60, v => v.MeshMirrorRetrySeconds = 10, 10, s => s.MeshMirrorRetrySeconds),
        Case("presenceIdleMinutes", s => s with { PresenceIdleMinutes = 11 }, 11, v => v.PresenceIdleMinutes = 20, 20, s => s.PresenceIdleMinutes),
        Case("presenceExpirySeconds", s => s with { PresenceExpirySeconds = 61 }, 61, v => v.PresenceExpirySeconds = 120, 120, s => s.PresenceExpirySeconds),
        // Folders
        Case("workspaceRoot", s => s with { WorkspaceRoot = @"E:\Work" }, @"E:\Work", v => v.WorkspaceRoot = @"F:\Repos", @"F:\Repos", s => s.WorkspaceRoot),
        Case("worktreeRoot", s => s with { WorktreeRoot = @"E:\wt" }, @"E:\wt", v => v.WorktreeRoot = @"F:\wt", @"F:\wt", s => s.WorktreeRoot),
        Case("tempRoot", s => s with { TempRoot = @"E:\Temp" }, @"E:\Temp", v => v.TempRoot = @"F:\Temp", @"F:\Temp", s => s.TempRoot),
        Case("launcherExe", s => s with { LauncherExe = @"E:\L\MindAttic.Launcher.exe" }, @"E:\L\MindAttic.Launcher.exe",
            v => v.LauncherExe = @"F:\L\MindAttic.Launcher.exe", @"F:\L\MindAttic.Launcher.exe", s => s.LauncherExe),
        Case("claudeExe", s => s with { ClaudeExe = @"E:\C\claude.exe" }, @"E:\C\claude.exe", v => v.ClaudeExe = @"F:\C\claude.exe", @"F:\C\claude.exe", s => s.ClaudeExe),
        // Gateway
        Case("gateway:enabled", s => s with { Gateway = s.Gateway with { Enabled = true } }, true, v => v.Gateway.Enabled = false, false, s => s.Gateway.Enabled),
        Case("gateway:bind", s => s with { Gateway = s.Gateway with { Bind = "100.64.0.1" } }, "100.64.0.1", v => v.Gateway.Bind = "0.0.0.0", "0.0.0.0", s => s.Gateway.Bind),
        Case("gateway:meshOverlay", s => s with { Gateway = s.Gateway with { MeshOverlay = "both" } }, "both", v => v.Gateway.MeshOverlay = "mindattic-mesh",
            "mindattic-mesh", s => s.Gateway.MeshOverlay),
        Case("gateway:meshTransport", s => s with { Gateway = s.Gateway with { MeshTransport = "both" } }, "both", v => v.Gateway.MeshTransport = "mindattic",
            "mindattic", s => s.Gateway.MeshTransport),
        Case("gateway:port", s => s with { Gateway = s.Gateway with { Port = 8443 } }, 8443, v => v.Gateway.Port = 9443, 9443, s => s.Gateway.Port),
        Case("gateway:maxStartPromptChars", s => s with { Gateway = s.Gateway with { MaxStartPromptChars = 12000 } }, 12000, v => v.Gateway.MaxStartPromptChars = 4000, 4000, s => s.Gateway.MaxStartPromptChars),
        Case("gateway:certPath", s => s with { Gateway = s.Gateway with { CertPath = @"C:\certs\old.pfx" } }, @"C:\certs\old.pfx",
            v => v.Gateway.CertPath = @"C:\certs\new.pfx", @"C:\certs\new.pfx", s => s.Gateway.CertPath),
        Case("gateway:certThumbprint", s => s with { Gateway = s.Gateway with { CertThumbprint = "AB12" } }, "AB12", v => v.Gateway.CertThumbprint = "CD34", "CD34",
            s => s.Gateway.CertThumbprint),
        Case("gateway:devCertNames", s => s with { Gateway = s.Gateway with { DevCertNames = ["box.tail.ts.net"] } }, new[] { "box.tail.ts.net" },
            v => v.Gateway.DevCertNames = ["100.64.0.9"], new[] { "100.64.0.9" }, s => s.Gateway.DevCertNames),
        Case("gateway:owner", s => s with { Gateway = s.Gateway with { Owner = "ryan" } }, "ryan", v => v.Gateway.Owner = "jordan", "jordan", s => s.Gateway.Owner),
        Case("gateway:tokenMinutes", s => s with { Gateway = s.Gateway with { TokenMinutes = 30 } }, 30, v => v.Gateway.TokenMinutes = 5, 5, s => s.Gateway.TokenMinutes),
        // Settings added without a case of their own (M.ORCH-T2895)
        Case("loginClaimMinutes", s => s with { LoginClaimMinutes = 7 }, 7, v => v.LoginClaimMinutes = 3, 3, s => s.LoginClaimMinutes),
        Case("meshPeerKeyGraceMinutes", s => s with { MeshPeerKeyGraceMinutes = 16 }, 16, v => v.MeshPeerKeyGraceMinutes = 3, 3, s => s.MeshPeerKeyGraceMinutes),
        Case("mirrorCheckTimeoutSeconds", s => s with { MirrorCheckTimeoutSeconds = 31 }, 31, v => v.MirrorCheckTimeoutSeconds = 3, 3, s => s.MirrorCheckTimeoutSeconds),
        Case("mirrorEchoMaxMs", s => s with { MirrorEchoMaxMs = 2001 }, 2001, v => v.MirrorEchoMaxMs = 3, 3, s => s.MirrorEchoMaxMs),
        Case("mirrorPendingInputMaxBytes", s => s with { MirrorPendingInputMaxBytes = 4097 }, 4097, v => v.MirrorPendingInputMaxBytes = 3, 3, s => s.MirrorPendingInputMaxBytes),
        Case("peerTermConnectTimeoutSeconds", s => s with { PeerTermConnectTimeoutSeconds = 8 }, 8, v => v.PeerTermConnectTimeoutSeconds = 12, 12, s => s.PeerTermConnectTimeoutSeconds),
        Case("peerTermReattachSeconds", s => s with { PeerTermReattachSeconds = 9 }, 9, v => v.PeerTermReattachSeconds = 2, 2, s => s.PeerTermReattachSeconds),
        Case("allocateSettleMinutes", s => s with { AllocateSettleMinutes = 13 }, 13, v => v.AllocateSettleMinutes = 3, 3, s => s.AllocateSettleMinutes),
        Case("coolOffMinClis", s => s with { CoolOffMinClis = 3 }, 3, v => v.CoolOffMinClis = 5, 5, s => s.CoolOffMinClis),
        Case("screenUsageTailChars", s => s with { ScreenUsageTailChars = 24577 }, 24577, v => v.ScreenUsageTailChars = 24578, 24578, s => s.ScreenUsageTailChars),
        Case("budgetTurnCap", s => s with { BudgetTurnCap = 400001L }, 400001L, v => v.BudgetTurnCap = 400002L, 400002L, s => s.BudgetTurnCap),
        Case("ticketCostsKeepDays", s => s with { TicketCostsKeepDays = 181 }, 181, v => v.TicketCostsKeepDays = 182, 182, s => s.TicketCostsKeepDays),
        Case("weeklyAllowanceKeepLog", s => s with { WeeklyAllowanceKeepLog = 203 }, 203, v => v.WeeklyAllowanceKeepLog = 204, 204, s => s.WeeklyAllowanceKeepLog),
        Case("loginLockKeepLog", s => s with { LoginLockKeepLog = 201 }, 201, v => v.LoginLockKeepLog = 202, 202, s => s.LoginLockKeepLog),
        Case("pacePlanReach", s => s with { PacePlanReach = 0.6d }, 0.6d, v => v.PacePlanReach = 0.7d, 0.7d, s => s.PacePlanReach),
        Case("pacePlanKeep", s => s with { PacePlanKeep = 401 }, 401, v => v.PacePlanKeep = 402, 402, s => s.PacePlanKeep),
        Case("limitCalibrationRecentHits", s => s with { LimitCalibrationRecentHits = 6 }, 6, v => v.LimitCalibrationRecentHits = 7, 7, s => s.LimitCalibrationRecentHits),
        Case("watchdogRecentMinutes", s => s with { WatchdogRecentMinutes = 11 }, 11, v => v.WatchdogRecentMinutes = 12, 12, s => s.WatchdogRecentMinutes),
        Case("transcriptHotMinutes", s => s with { TranscriptHotMinutes = 11 }, 11, v => v.TranscriptHotMinutes = 12, 12, s => s.TranscriptHotMinutes),
        Case("transcriptFullCheckMinutes", s => s with { TranscriptFullCheckMinutes = 6 }, 6, v => v.TranscriptFullCheckMinutes = 7, 7, s => s.TranscriptFullCheckMinutes),
        Case("loopDetectorWindow", s => s with { LoopDetectorWindow = 13 }, 13, v => v.LoopDetectorWindow = 14, 14, s => s.LoopDetectorWindow),
        Case("loopDetectorThreshold", s => s with { LoopDetectorThreshold = 6 }, 6, v => v.LoopDetectorThreshold = 7, 7, s => s.LoopDetectorThreshold),
        Case("reminderLateMinutes", s => s with { ReminderLateMinutes = 6 }, 6, v => v.ReminderLateMinutes = 7, 7, s => s.ReminderLateMinutes),
        Case("reminderAfterTimeoutMinutes", s => s with { ReminderAfterTimeoutMinutes = 11 }, 11, v => v.ReminderAfterTimeoutMinutes = 12, 12, s => s.ReminderAfterTimeoutMinutes),
        Case("reminderKeepSentDays", s => s with { ReminderKeepSentDays = 31 }, 31, v => v.ReminderKeepSentDays = 32, 32, s => s.ReminderKeepSentDays),
        Case("apiSpendRateWindowHours", s => s with { ApiSpendRateWindowHours = 25 }, 25, v => v.ApiSpendRateWindowHours = 26, 26, s => s.ApiSpendRateWindowHours),
        Case("apiSpendKeepDays", s => s with { ApiSpendKeepDays = 121 }, 121, v => v.ApiSpendKeepDays = 122, 122, s => s.ApiSpendKeepDays),
        Case("billingSwitchRetryMinutes", s => s with { BillingSwitchRetryMinutes = 6 }, 6, v => v.BillingSwitchRetryMinutes = 7, 7, s => s.BillingSwitchRetryMinutes),
        Case("statusHeartbeatSeconds", s => s with { StatusHeartbeatSeconds = 21 }, 21, v => v.StatusHeartbeatSeconds = 22, 22, s => s.StatusHeartbeatSeconds),
        Case("statusSilentSeconds", s => s with { StatusSilentSeconds = 66 }, 66, v => v.StatusSilentSeconds = 67, 67, s => s.StatusSilentSeconds),
        Case("mailStaleMinutes", s => s with { MailStaleMinutes = 21 }, 21, v => v.MailStaleMinutes = 22, 22, s => s.MailStaleMinutes),
        Case("mailEverySeconds", s => s with { MailEverySeconds = 16 }, 16, v => v.MailEverySeconds = 17, 17, s => s.MailEverySeconds),
        Case("conventionAuditMinRepos", s => s with { ConventionAuditMinRepos = 4 }, 4, v => v.ConventionAuditMinRepos = 5, 5, s => s.ConventionAuditMinRepos),
        Case("conventionAuditMissingThreshold", s => s with { ConventionAuditMissingThreshold = 0.7d }, 0.7d, v => v.ConventionAuditMissingThreshold = 0.8d, 0.8d, s => s.ConventionAuditMissingThreshold),
        Case("ticketActivityFeedBatch", s => s with { TicketActivityFeedBatch = 501 }, 501, v => v.TicketActivityFeedBatch = 502, 502, s => s.TicketActivityFeedBatch),
        Case("closedTicketMaxHistoryReads", s => s with { ClosedTicketMaxHistoryReads = 101 }, 101, v => v.ClosedTicketMaxHistoryReads = 102, 102, s => s.ClosedTicketMaxHistoryReads),
        Case("orphanWatchMaxPaths", s => s with { OrphanWatchMaxPaths = 13 }, 13, v => v.OrphanWatchMaxPaths = 14, 14, s => s.OrphanWatchMaxPaths),
        Case("mainTestsMaxIncomplete", s => s with { MainTestsMaxIncomplete = 4 }, 4, v => v.MainTestsMaxIncomplete = 5, 5, s => s.MainTestsMaxIncomplete),
        Case("branchTestMaxNamedFailures", s => s with { BranchTestMaxNamedFailures = 11 }, 11, v => v.BranchTestMaxNamedFailures = 12, 12, s => s.BranchTestMaxNamedFailures),
        Case("ticketCostsMinBasis", s => s with { TicketCostsMinBasis = 4 }, 4, v => v.TicketCostsMinBasis = 5, 5, s => s.TicketCostsMinBasis),
        Case("workUnitsMinSuggestBasis", s => s with { WorkUnitsMinSuggestBasis = 11 }, 11, v => v.WorkUnitsMinSuggestBasis = 12, 12, s => s.WorkUnitsMinSuggestBasis),
        Case("milestoneForecastSlipMargin", s => s with { MilestoneForecastSlipMargin = 0.3d }, 0.3d, v => v.MilestoneForecastSlipMargin = 0.4d, 0.4d, s => s.MilestoneForecastSlipMargin),
        Case("milestoneForecastWindowDays", s => s with { MilestoneForecastWindowDays = 15 }, 15, v => v.MilestoneForecastWindowDays = 16, 16, s => s.MilestoneForecastWindowDays),
        Case("underTargetPercent", s => s with { UnderTargetPercent = 91d }, 91d, v => v.UnderTargetPercent = 92d, 92d, s => s.UnderTargetPercent),
        Case("pacerStepSeconds", s => s with { PacerStepSeconds = 21d }, 21d, v => v.PacerStepSeconds = 22d, 22d, s => s.PacerStepSeconds),
        Case("weeklyMinWeekRise", s => s with { WeeklyMinWeekRise = 2d }, 2d, v => v.WeeklyMinWeekRise = 3d, 3d, s => s.WeeklyMinWeekRise),
        Case("reportedMinPercent", s => s with { ReportedMinPercent = 6d }, 6d, v => v.ReportedMinPercent = 7d, 7d, s => s.ReportedMinPercent),
        Case("reportedMinDeltaPercent", s => s with { ReportedMinDeltaPercent = 5d }, 5d, v => v.ReportedMinDeltaPercent = 6d, 6d, s => s.ReportedMinDeltaPercent),
        Case("paceLedgerMinGapPercent", s => s with { PaceLedgerMinGapPercent = 3d }, 3d, v => v.PaceLedgerMinGapPercent = 4d, 4d, s => s.PaceLedgerMinGapPercent),
        Case("paceLedgerTargetPercent", s => s with { PaceLedgerTargetPercent = 97d }, 97d, v => v.PaceLedgerTargetPercent = 98d, 98d, s => s.PaceLedgerTargetPercent),
        Case("paceLedgerOkPercent", s => s with { PaceLedgerOkPercent = 96d }, 96d, v => v.PaceLedgerOkPercent = 94d, 94d, s => s.PaceLedgerOkPercent),
        Case("roadmapClosedEpicDays", s => s with { RoadmapClosedEpicDays = 30 }, 30, v => v.RoadmapClosedEpicDays = 7, 7, s => s.RoadmapClosedEpicDays),
        Case("roadmapWorkingCredit", s => s with { RoadmapWorkingCredit = 0.25d }, 0.25d, v => v.RoadmapWorkingCredit = 0.75d, 0.75d, s => s.RoadmapWorkingCredit),
        Case("allocateCooldownMinutes", s => s with { AllocateCooldownMinutes = 14 }, 14, v => v.AllocateCooldownMinutes = 3, 3, s => s.AllocateCooldownMinutes),
        Case("allocateClaimIdleMinutes", s => s with { AllocateClaimIdleMinutes = 15 }, 15, v => v.AllocateClaimIdleMinutes = 3, 3, s => s.AllocateClaimIdleMinutes),
        Case("rebalanceCoolDownMinutes", s => s with { RebalanceCoolDownMinutes = 17 }, 17, v => v.RebalanceCoolDownMinutes = 3, 3, s => s.RebalanceCoolDownMinutes),
        Case("failoverConfirmMinutes", s => s with { FailoverConfirmMinutes = 18 }, 18, v => v.FailoverConfirmMinutes = 3, 3, s => s.FailoverConfirmMinutes),
        Case("failoverIdleConfirmMinutes", s => s with { FailoverIdleConfirmMinutes = 19 }, 19, v => v.FailoverIdleConfirmMinutes = 3, 3, s => s.FailoverIdleConfirmMinutes),
        Case("failoverGoneMinutes", s => s with { FailoverGoneMinutes = 21 }, 21, v => v.FailoverGoneMinutes = 3, 3, s => s.FailoverGoneMinutes),
        Case("failoverBackRetryMinutes", s => s with { FailoverBackRetryMinutes = 22 }, 22, v => v.FailoverBackRetryMinutes = 3, 3, s => s.FailoverBackRetryMinutes),
        Case("rebalanceMinGainPercent", s => s with { RebalanceMinGainPercent = 11 }, 11d, v => v.RebalanceMinGainPercent = 12, 12d, s => s.RebalanceMinGainPercent),
        Case("moveTimeoutMinutes", s => s with { MoveTimeoutMinutes = 31 }, 31d, v => v.MoveTimeoutMinutes = 12, 12d, s => s.MoveTimeoutMinutes),
        Case("moveGoneAfterMinutes", s => s with { MoveGoneAfterMinutes = 6 }, 6d, v => v.MoveGoneAfterMinutes = 12, 12d, s => s.MoveGoneAfterMinutes),
        Case("teamWallRefreshSeconds", s => s with { TeamWallRefreshSeconds = 11 }, 11d, v => v.TeamWallRefreshSeconds = 12, 12d, s => s.TeamWallRefreshSeconds),
        Case("limitWakeGraceMinutes", s => s with { LimitWakeGraceMinutes = 2 }, 2d, v => v.LimitWakeGraceMinutes = 12, 12d, s => s.LimitWakeGraceMinutes),
        Case("limitWakeForgetHours", s => s with { LimitWakeForgetHours = 7 }, 7d, v => v.LimitWakeForgetHours = 12, 12d, s => s.LimitWakeForgetHours),
        Case("limitResumeDelayMinutes", s => s with { LimitResumeDelayMinutes = 2 }, 2d, v => v.LimitResumeDelayMinutes = 12, 12d, s => s.LimitResumeDelayMinutes),
        Case("limitResetDriftMinutes", s => s with { LimitResetDriftMinutes = 16 }, 16d, v => v.LimitResetDriftMinutes = 12, 12d, s => s.LimitResetDriftMinutes),
        Case("parkWakeGraceMinutes", s => s with { ParkWakeGraceMinutes = 3 }, 3d, v => v.ParkWakeGraceMinutes = 12, 12d, s => s.ParkWakeGraceMinutes),
        Case("parkCronLifeDays", s => s with { ParkCronLifeDays = 8 }, 8d, v => v.ParkCronLifeDays = 12, 12d, s => s.ParkCronLifeDays),
        Case("parkUnknownWakeLifeHours", s => s with { ParkUnknownWakeLifeHours = 25 }, 25d, v => v.ParkUnknownWakeLifeHours = 12, 12d, s => s.ParkUnknownWakeLifeHours),
        Case("gateway:mirrorProbeMaxMinutes", s => s with { Gateway = s.Gateway with { MirrorProbeMaxMinutes = 11 } }, 11, v => v.Gateway.MirrorProbeMaxMinutes = 3, 3, s => s.Gateway.MirrorProbeMaxMinutes),
        Case("gateway:uiStreamPingSeconds", s => s with { Gateway = s.Gateway with { UiStreamPingSeconds = 16 } }, 16, v => v.Gateway.UiStreamPingSeconds = 3, 3, s => s.Gateway.UiStreamPingSeconds),
        Case("gateway:uiStreamTimeoutSeconds", s => s with { Gateway = s.Gateway with { UiStreamTimeoutSeconds = 31 } }, 31, v => v.Gateway.UiStreamTimeoutSeconds = 3, 3, s => s.Gateway.UiStreamTimeoutSeconds),
        Case("gateway:uiFollowPollMs", s => s with { Gateway = s.Gateway with { UiFollowPollMs = 1001 } }, 1001, v => v.Gateway.UiFollowPollMs = 200, 200, s => s.Gateway.UiFollowPollMs),
    ];

    [TestCaseSource(nameof(Cases))]
    public void Each_setting_is_imported_once_then_read_from_the_Vault_and_mirrored_to_the_hooks_row(SettingCase c)
    {
        // Today: the value lives in the database row, written before LAMP.
        var row = Row();
        row.SaveSettings(c.PutOld(row.LoadSettings()));
        Assume.That(c.Read(row.LoadSettings()), Is.EqualTo(c.Old), "the row holds today's value");
        Assert.That(vault.Exists(), Is.False);

        // First read under LAMP imports it into the Vault, and it is the value in force: no change for the user.
        var store = Store();
        Assert.That(c.Read(store.LoadSettings()), Is.EqualTo(c.Old), "today's value still in force after the import");
        Assert.That(vault.Exists(), Is.True, "imported into the Vault file");
        Assert.That(c.Read(vault.Load().ApplyTo(new OrchestratorSettings())), Is.EqualTo(c.Old), "the Vault file holds today's value");
        Assert.That(JsonNode.Parse(File.ReadAllText(vault.FilePath))!.AsObject().ContainsKey(c.Name.Split(':')[0]), Is.True,
            "stored under its manifest name");

        // An edit in MindAttic.Vault.Desktop: the Vault's value is the one the app reads, at once.
        vault.Update(c.PutNew);
        Assert.That(c.Read(store.LoadSettings()), Is.EqualTo(c.New), "the Vault's value is what the app uses");
        Assert.That(c.Read(Store().LoadSettings()), Is.EqualTo(c.New), "a new process reads it too");

        // The daemon's sync copies it into the row the hooks read (stdlib sqlite3), and the status bus pushes it.
        Assert.That(store.SyncVaultSettings(), Is.True);
        Assert.That(c.Read(Row().LoadSettings()), Is.EqualTo(c.New), "the hooks' row has the Vault's value");
        Assert.That(store.SyncVaultSettings(), Is.False, "in sync now: nothing more is written");

        // The manifest Vault.Desktop renders names it.
        var names = SettingsManifestBuilder.Build<OrchestratorVaultSettings>().AllFields().Select(f => f.Name).ToList();
        Assert.That(names, Does.Contain(Prefix + c.Name));
    }

    [Test]
    public void EverySettingHasItsOwnTest()
    {
        var leaves = SettingsManifestBuilder.Build<OrchestratorVaultSettings>().AllFields()
            .Where(f => f.Kind != SettingKind.Object).Select(f => f.Name[Prefix.Length..]).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var tested = All.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.That(tested, Is.Unique);
        Assert.That(tested, Is.EqualTo(leaves), "one case per Vault setting, no more, no fewer");
    }

    // ── Manifest ──────────────────────────────────────────────────────────

    /// <summary>Fields whose names hold "key", "password" or "secret" but whose values are not secrets: MeshPeerKeyGraceMinutes
    /// (M.ORCH-T2849) is a number of minutes a re-admitted peer's previous key stays valid, not the key (M.ORCH-T2891).</summary>
    static readonly string[] NotSecretsDespiteTheirNames =
    {
        nameof(OrchestratorVaultSettings.MeshPeerKeyGraceMinutes), nameof(OrchestratorVaultSettings.TermSendKeysTimeoutSeconds),
        nameof(OrchestratorVaultSettings.TermSendKeysTrailingFrameMs),
    };

    /// <summary>The manifest's name for a setting: the prefix and the property name in camel case.</summary>
    static string ManifestName(string property) => Prefix + char.ToLowerInvariant(property[0]) + property[1..];

    [Test]
    public void The_manifest_builds_with_every_field_labeled_grouped_and_no_secrets()
    {
        var manifest = SettingsManifestBuilder.Build<OrchestratorVaultSettings>();
        Assert.That((manifest.AppId, manifest.DisplayName, manifest.Scope), Is.EqualTo(("Orchestrator", "MindAttic.Orchestrator", SettingsManifest.LocalScope)),
            "per machine: the daemon, its folders, ports and database are this machine's");
        Assert.That(manifest.ConfigurationPrefix, Is.EqualTo("MindAttic:Settings:Orchestrator"));
        foreach (var field in manifest.AllFields())
        {
            Assert.That(field.Label, Is.Not.Empty, field.Name);
            Assert.That(field.Group, Is.Not.EqualTo(SettingsManifest.DefaultGroup), field.Name + " sits in a named group");
            Assert.That(field.Kind, Is.Not.EqualTo(SettingKind.Unknown), field.Name + " has an editor");
            if (NotSecretsDespiteTheirNames.Select(ManifestName).Contains(field.Name)) continue;
            Assert.That(field.Name, Does.Not.Contain("key").IgnoreCase.And.Not.Contain("password").IgnoreCase.And.Not.Contain("secret").IgnoreCase, "no secrets");
        }
        Assert.That(NotSecretsDespiteTheirNames.Select(ManifestName), Is.SubsetOf(manifest.AllFields().Select(f => f.Name)), "every exemption is still a field");
        Assert.That(manifest.Credentials.Select(c => c.ProviderId), Is.EqualTo(new[] { "claude" }), "Claude's key, from the shared named keys");
        Assert.That(manifest.AllFields().Select(f => f.Group).Distinct(),
            Is.EquivalentTo(new[] { "Budget", "Pacing", "Scheduler", "Logins", "Reviews", "Alerts", "Memory", "Health", "Dashboard", "Folders", "Gateway", "Tickets" }));
    }

    [Test]
    public void The_manifest_is_written_beside_the_Vault_file_on_the_first_read()
    {
        Store().LoadSettings();
        var manifest = SettingsManifestFile.TryRead(Path.Combine(vault.Directory, SettingsManifest.FileName));
        Assert.That(manifest, Is.Not.Null);
        Assert.That(manifest!.AppId, Is.EqualTo(OrchestratorVaultSettings.AppId));
    }

    [Test]
    public void The_manifest_command_imports_todays_settings_writes_the_manifest_and_exits()
    {
        var row = Row();
        row.SaveSettings(row.LoadSettings() with { MaxConcurrentSessions = 6, AutoLogin = false, PaceCurveK = 0.1 });
        var output = new StringWriter();
        Assert.That(OrchestratorSettingsManifest.TryRun(["--write-settings-manifest"], output, out var exit, Store()), Is.True);
        Assert.That(exit, Is.Zero, output.ToString());
        Assert.That(output.ToString(), Does.Contain(SettingsManifest.FileName));
        var imported = vault.Load();
        Assert.That((imported.MaxConcurrentSessions, imported.AutoLogin, imported.PaceCurveK), Is.EqualTo((6, false, 0.1)), "today's values, not defaults");
        Assert.That(File.Exists(Path.Combine(vault.Directory, SettingsManifest.FileName)), Is.True);

        Assert.That(OrchestratorSettingsManifest.TryRun(["status"], output, out _, Store()), Is.False, "anything else runs the app");
        Assert.That(OrchestratorSettingsManifest.TryRun(["--write-settings-manifest"], output, out exit, Row()), Is.True);
        Assert.That(exit, Is.EqualTo(1), "a scratch store has no Vault to write");
    }

    [Test]
    public void The_manifest_command_seeds_nothing_when_the_settings_row_cant_be_read()
    {
        Row().SaveSettings(new OrchestratorSettings());
        using (var c = Row().Db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "UPDATE settings SET value = '{not json' WHERE name = 'WarnPercent';";
            cmd.ExecuteNonQuery();
        }
        Assert.That(OrchestratorSettingsManifest.TryRun(["--write-settings-manifest"], new StringWriter(), out var exit, Store()), Is.True);
        Assert.That(exit, Is.EqualTo(1));
        Assert.That(vault.Exists(), Is.False, "defaults never stand in for the real values");
    }

    // ── Defaults and import ───────────────────────────────────────────────

    [Test]
    public void LoadOrSeed_on_an_empty_folder_seeds_exactly_todays_defaults()
    {
        var seeded = vault.LoadOrSeed();
        Assert.That(seeded.SameAs(OrchestratorVaultSettings.From(new OrchestratorSettings())), Is.True,
            "the Vault's first-run defaults are the orchestrator's own");
        Assert.That(System.Text.Json.JsonSerializer.Serialize(seeded.ApplyTo(new OrchestratorSettings())),
            Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(new OrchestratorSettings())));
    }

    [Test]
    public void A_fresh_install_reads_the_same_defaults_as_before()
    {
        var before = System.Text.Json.JsonSerializer.Serialize(Row().LoadSettings());
        Assert.That(System.Text.Json.JsonSerializer.Serialize(Store().LoadSettings()), Is.EqualTo(before));
        Assert.That(vault.Exists(), Is.True, "seeded");
    }

    [Test]
    public void Todays_real_settings_import_unchanged()
    {
        // The shape of this machine's row on 2026-10-31 (no secrets in it): every value the app read before is the value after.
        var today = new OrchestratorSettings
        {
            AutoLogin = false, RebalanceLogins = false, MaxConcurrentSessions = 6, OrphanRedispatches = 0, PaceCurveK = 0.1,
            ExemptCommands = ["/pacing", "/deploy", "/run"], Theme = "Dark", WorktreeRoot = @"D:\Projects\MindAttic.worktrees",
        };
        Row().SaveSettings(today);
        var after = Store().LoadSettings();
        Assert.That(System.Text.Json.JsonSerializer.Serialize(after), Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(Row().LoadSettings())));
        Assert.That(System.Text.Json.JsonSerializer.Serialize(after), Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(today)));
    }

    [Test]
    public void The_import_happens_once_and_never_overwrites_the_Vault()
    {
        Row().SaveSettings(new OrchestratorSettings { WarnPercent = 70 });
        Store().LoadSettings();
        vault.Update(v => v.WarnPercent = 85);
        Assert.That(Store().LoadSettings().WarnPercent, Is.EqualTo(85), "a second start doesn't import over the Vault");
        Assert.That(vault.Load().WarnPercent, Is.EqualTo(85));
    }

    [Test]
    public void The_old_row_is_left_as_it_was_by_the_import()
    {
        var row = Row();
        row.SaveSettings(new OrchestratorSettings { WarnPercent = 70, Reservations = new() { ["X-T1"] = 5 } });
        var before = System.Text.Json.JsonSerializer.Serialize(row.LoadSettings());
        Store().LoadSettings();
        Assert.That(System.Text.Json.JsonSerializer.Serialize(Row().LoadSettings()), Is.EqualTo(before), "the rollback");
    }

    [Test]
    public void What_the_Vault_doesnt_own_stays_in_the_row_through_every_sync()
    {
        var remote = new GatewayRemote { Name = "jordan", Url = "https://100.64.0.2:7443" };
        var row = Row();
        row.SaveSettings(new OrchestratorSettings
        {
            Reservations = new() { ["X-T1"] = 5 }, RepoOrgs = new() { ["Prose"] = "org-2" }, RepoMaxSessions = new() { ["Prose"] = 3 },
            RepoBudgetPercent = new() { ["Prose"] = 40 }, ModelOverrides = new() { ["GTFO.*"] = "sonnet" }, ApiCreditUsd = 25,
            Gateway = new GatewaySettings { Remotes = [remote] },
        });
        var store = Store();
        store.LoadSettings();
        vault.Update(v => { v.MaxConcurrentSessions = 9; v.Gateway.Port = 9443; });
        Assert.That(store.SyncVaultSettings(), Is.True);
        foreach (var s in new[] { store.LoadSettings(), Row().LoadSettings() })
        {
            Assert.That((s.MaxConcurrentSessions, s.Gateway.Port), Is.EqualTo((9, 9443)));
            Assert.That(s.Reservations["X-T1"], Is.EqualTo(5));
            Assert.That((s.RepoOrgs["Prose"], s.RepoMaxSessions["Prose"], s.RepoBudgetPercent["Prose"], s.ModelOverrides["GTFO.*"]),
                Is.EqualTo(("org-2", 3, 40, "sonnet")));
            Assert.That(s.ApiCreditUsd, Is.EqualTo(25));
            Assert.That(s.Gateway.Remotes.Single().Name, Is.EqualTo("jordan"), "the teammates (sealed tokens) never go to the Vault");
        }
        Assert.That(File.ReadAllText(vault.FilePath), Does.Not.Contain("remotes").IgnoreCase.And.Not.Contain("reservations").IgnoreCase);
    }

    // ── Writes, merges and live apply ─────────────────────────────────────

    [Test]
    public void A_change_the_orchestrator_makes_itself_is_written_to_the_Vault_too()
    {
        // orchestrator settings --max-sessions 8, /allocate off, the sun/moon switch: they save the settings through the store.
        var store = Store();
        store.SaveSettings(store.LoadSettingsToChange() with { MaxConcurrentSessions = 8, Allocate = false, Theme = "Light" });
        var v = vault.Load();
        Assert.That((v.MaxConcurrentSessions, v.Allocate, v.Theme), Is.EqualTo((8, false, "Light")));
        Assert.That(Row().LoadSettings().MaxConcurrentSessions, Is.EqualTo(8), "and the hooks' row");
        Assert.That(store.SyncVaultSettings(), Is.False, "already in agreement");

        // Update (a transaction) too: the change is made to the Vault's values.
        vault.Update(x => x.WarnPercent = 66);
        store.Update<OrchestratorSettings>(JsonStore.SettingsName, s => s.Approved = null);
        Assert.That((Row().LoadSettings().WarnPercent, vault.Load().WarnPercent), Is.EqualTo((66, 66)), "an Update never puts the stale row back");
    }

    [Test]
    public void A_write_that_reached_only_the_row_still_lands_and_a_Vault_edit_still_wins()
    {
        var store = Store();
        store.SaveSettings(store.LoadSettingsToChange() with { WarnPercent = 70, MaxSubagents = 10 });
        // A copy from before LAMP (still running while the new one starts) changes the row only.
        Row().SaveSettings(Row().LoadSettings() with { MaxSubagents = 4 });
        // Meanwhile Vault.Desktop changes another field.
        vault.Update(v => v.WarnPercent = 90);
        var merged = store.LoadSettings();
        Assert.That((merged.MaxSubagents, merged.WarnPercent), Is.EqualTo((4, 90)), "each side's change kept");
        Assert.That(store.SyncVaultSettings(), Is.True);
        Assert.That((vault.Load().MaxSubagents, Row().LoadSettings().WarnPercent), Is.EqualTo((4, 90)), "both now agree");

        // Both change the same field: the Vault's edit wins.
        Row().SaveSettings(Row().LoadSettings() with { MaxSubagents = 2 });
        vault.Update(v => v.MaxSubagents = 12);
        Assert.That(store.LoadSettings().MaxSubagents, Is.EqualTo(12));
    }

    [Test]
    public void An_unreadable_Vault_file_leaves_the_rows_values_in_force_never_the_defaults()
    {
        Row().SaveSettings(new OrchestratorSettings { MaxConcurrentSessions = 6, Allocate = false });
        Store().LoadSettings();
        File.WriteAllText(vault.FilePath, "{ \"maxConcurrentSessions\": 9, oops");
        var s = Store().LoadSettings();
        Assert.That((s.MaxConcurrentSessions, s.Allocate), Is.EqualTo((6, false)));
        Assert.That(Store().SyncVaultSettings(), Is.False, "nothing is synced from a file that can't be read");
        Assert.That(File.ReadAllText(vault.FilePath), Does.Contain("oops"), "left for you to fix");
    }

    [Test]
    public void A_settings_row_that_cant_be_read_is_never_overlaid_or_imported()
    {
        Row().SaveSettings(new OrchestratorSettings());
        using (var c = Row().Db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "UPDATE settings SET value = '{not json' WHERE name = 'WarnPercent';";
            cmd.ExecuteNonQuery();
        }
        Assert.That(Store().TryLoadSettings(out _), Is.False, "said, as before LAMP");
        Assert.That(vault.Exists(), Is.False);
        Assert.That(Store().SyncVaultSettings(), Is.False);
    }

    [Test]
    public void A_scratch_store_has_no_Vault_and_reads_its_row_exactly_as_before()
    {
        var row = Row();
        Assert.That(row.Vault, Is.Null);
        row.SaveSettings(new OrchestratorSettings { WarnPercent = 61 });
        Assert.That(row.LoadSettings().WarnPercent, Is.EqualTo(61));
        Assert.That(row.SyncVaultSettings(), Is.False);
        Assert.That(row.WatchVault(() => { }), Is.Null);
        Assert.That(Directory.Exists(vault.Directory), Is.False);
    }

    [Test]
    public void The_live_store_uses_the_Vault_app_folder_under_the_local_root()
    {
        var path = JsonSettingsStore<OrchestratorVaultSettings>.ForSettingsApp().FilePath;
        Assert.That(path, Is.EqualTo(Path.Combine(VaultIsolation.LocalRoot, "Orchestrator", "settings.json")), "Local scope, the test's temp root");
        Assert.That(path, Does.Not.StartWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindAttic")),
            "never the real AppData in a test");
    }

    [Test]
    public void A_save_in_Vault_Desktop_is_noticed_and_applied_live()
    {
        var store = Store();
        store.LoadSettings();
        using var applied = new ManualResetEventSlim();
        using var watch = store.WatchVault(() => { if (store.SyncVaultSettings()) applied.Set(); });
        Assert.That(watch, Is.Not.Null);
        vault.Update(v => v.TabBlinkTokens = 4321);
        Assert.That(applied.Wait(TimeSpan.FromSeconds(10)), Is.True, "the watcher synced it");
        Assert.That(Row().LoadSettings().TabBlinkTokens, Is.EqualTo(4321), "in the row the hooks and every dashboard read");
    }

    // ── What consumes them ────────────────────────────────────────────────

    [Test]
    public void The_workspace_root_from_the_Vault_is_the_daemons_workspace()
    {
        var store = Store();
        store.LoadSettings();
        vault.Update(v => v.WorkspaceRoot = @"E:\Elsewhere");
        Assert.That(OrchestratorOptions.Load(store).WorkspaceRoot, Is.EqualTo(@"E:\Elsewhere"));
        vault.Update(v => v.WorkspaceRoot = null);
        Assert.That(OrchestratorOptions.Load(store).WorkspaceRoot, Is.EqualTo(new OrchestratorOptions().WorkspaceRoot), "empty is the default workspace");
    }

    [Test]
    public void The_theme_from_the_Vault_is_the_dashboards_theme()
    {
        var store = Store();
        store.LoadSettings();
        vault.Update(v => v.Theme = "Light");
        Assert.That(MindAttic.Orchestrator.Wpf.ThemeChoice.Saved(store), Is.EqualTo(MindAttic.Components.Wpf.Controls.MaThemeMode.Light));
        vault.Update(v => v.Theme = null);
        Assert.That(MindAttic.Orchestrator.Wpf.ThemeChoice.Saved(store), Is.EqualTo(MindAttic.Components.Wpf.Controls.MaThemeMode.Dark));
        // The sun/moon switch saves through the store, into the Vault.
        Assert.That(MindAttic.Orchestrator.Wpf.ThemeChoice.Save(store, MindAttic.Components.Wpf.Controls.MaThemeMode.Light), Is.True);
        Assert.That(vault.Load().Theme, Is.EqualTo("Light"));
    }

    [Test]
    public void The_gateway_runs_with_the_Vaults_address_port_and_certificate()
    {
        var store = Store();
        store.LoadSettings();
        vault.Update(v =>
        {
            v.Gateway.Bind = "100.64.0.1";
            v.Gateway.Port = 9443;
            v.Gateway.CertThumbprint = "AB12";
            v.Gateway.TokenMinutes = 5;
        });
        var args = store.LoadSettings().Gateway.Arguments();
        Assert.That(args, Is.EqualTo(new[] { "serve", "--bind", "100.64.0.1", "--port", "9443", "--cert-thumbprint", "AB12", "--token-minutes", "5" }));
    }

    [Test]
    public void The_remote_start_prompt_limit_from_the_Vault_reaches_the_gateway()
    {
        var store = Store();
        Assert.That(store.LoadSettings().Gateway.MaxStartPromptChars, Is.EqualTo(Term.TermGateway.DefaultMaxStartPromptChars));
        vault.Update(v => v.Gateway.MaxStartPromptChars = 2000);
        var gateway = store.LoadSettings().Gateway;
        Assert.That(gateway.MaxStartPromptChars, Is.EqualTo(2000));
        Assert.That(gateway.Arguments(), Does.Contain("--max-start-prompt").And.Contain("2000"));
    }

    [Test]
    public void The_weekly_reserve_from_the_Vault_is_where_every_cli_stops()
    {
        var store = Store();
        store.LoadSettings();
        vault.Update(v => v.WeeklyReservePercent = 20);
        Assert.That(store.LoadSettings().WeeklyStopPercent, Is.EqualTo(80));
    }

    [Test]
    public void The_pace_gates_exempt_commands_reach_the_row_it_reads()
    {
        // pace-gate.py reads ExemptCommands from the settings table through stdlib sqlite3.
        var store = Store();
        store.LoadSettings();
        vault.Update(v => v.ExemptCommands = ["/deploy"]);
        store.SyncVaultSettings();
        using var c = Row().Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE name = 'ExemptCommands';";
        Assert.That(cmd.ExecuteScalar(), Is.EqualTo("[\"/deploy\"]"));
    }

    // ── Keys ──────────────────────────────────────────────────────────────

    private (NamedKeyStore Keys, string Root) Keys()
    {
        var root = Path.Combine(dir, "keys");
        return (new NamedKeyStore(root, new KeyAssignmentStore(Path.Combine(root, KeyAssignmentStore.Bucket))), root);
    }

    [Test]
    public void With_no_key_assigned_the_orchestrator_bills_the_key_it_always_did()
    {
        var (keys, _) = Keys();
        keys.Add("claude", "shared", "sk-ant-shared-0000000000000000000000");
        var orchestrator = new OrchestratorKeys(keys, fallback: () => "sk-ant-old-path-000000000000000000000");
        Assert.That(orchestrator.HasAssignment("claude"), Is.False);
        Assert.That(orchestrator.ClaudeKey(), Is.EqualTo("sk-ant-old-path-000000000000000000000"), "the keyring's Claude key, as before LAMP");
    }

    [Test]
    public void A_key_assigned_to_the_orchestrator_in_Vault_is_the_one_it_bills_skipping_a_failed_one()
    {
        var (keys, root) = Keys();
        keys.Add("claude", "shared", "sk-ant-shared-0000000000000000000000");
        keys.Add("claude", "2026-10-31 Orchestrator", "sk-ant-assigned-00000000000000000000");
        keys.Add("claude", "spare", "sk-ant-spare-00000000000000000000000");
        keys.Assignments.Set(OrchestratorVaultSettings.AppId, "claude", ["2026-10-31 Orchestrator", "spare"]);
        var health = new KeyHealthStore(Path.Combine(root, "health"));
        var orchestrator = new OrchestratorKeys(keys, health, fallback: () => "never");
        Assert.That(orchestrator.ClaudeKey(), Is.EqualTo("sk-ant-assigned-00000000000000000000"));

        // The first assigned key failed authentication (401): the next assigned one is used.
        new KeySelector(new FileKeySource(keys), health).ReportFailure("claude", "2026-10-31 Orchestrator", KeyFailureKind.Auth);
        Assert.That(orchestrator.ClaudeKey(), Is.EqualTo("sk-ant-spare-00000000000000000000000"));
    }

    [Test]
    public void The_billing_switch_reads_its_key_through_the_orchestrators_named_keys()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Core", "Billing", "BillingSwitch.cs"));
        Assert.That(source, Does.Contain("VaultKey { get; init; } = () => OrchestratorKeys.ForCurrentUser().ClaudeKey();"));
        Assert.That(source, Does.Not.Contain("AppScopedCredentialStore"));
    }

    // ── The cog ───────────────────────────────────────────────────────────

    private sealed class FakeLauncher(bool running) : IVaultDesktopLauncher
    {
        public List<VaultOpenRequest> Sent { get; } = [];
        public List<VaultOpenRequest> Started { get; } = [];

        public bool TrySend(VaultOpenRequest request)
        {
            if (running) Sent.Add(request);
            return running;
        }

        public bool TryStart(VaultOpenRequest request)
        {
            Started.Add(request);
            return true;
        }
    }

    [Test]
    public void The_cog_opens_Vault_Desktop_at_the_Orchestrator_tab()
    {
        var launcher = new FakeLauncher(running: true);
        VaultSettings.Launcher = launcher;
        Assert.That(OrchestratorVaultSettings.OpenInVault(), Is.True);
        Assert.That(launcher.Sent.Single().ToArgs(), Is.EqualTo(new[] { "--app", "Orchestrator" }));

        Assert.That(OrchestratorVaultSettings.OpenInVault(Prefix + "maxConcurrentSessions"), Is.True);
        Assert.That(launcher.Sent[1].ToArgs(), Is.EqualTo(new[] { "--app", "Orchestrator", "--setting", Prefix + "maxConcurrentSessions" }));

        var closed = new FakeLauncher(running: false);
        VaultSettings.Launcher = closed;
        Assert.That(OrchestratorVaultSettings.OpenInVault(), Is.True);
        Assert.That(closed.Started.Single().AppId, Is.EqualTo("Orchestrator"), "started when it isn't running");
    }

    [Test]
    public void The_dashboards_cog_command_opens_the_Vault_and_says_so_when_it_cant()
    {
        Assert.That(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.OpenSettingsWith(() => true), Is.Null);
        var toast = MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.OpenSettingsWith(() => false);
        Assert.That(toast!.Title, Does.Contain("MindAttic Vault"));
        Assert.That(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.OpenSettingsWith(() => throw new IOException("pipe")), Is.Not.Null, "never throws");

        var phases = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Wpf", "ViewModels", "MainViewModel.Phases.cs"));
        Assert.That(phases, Does.Contain("OpenSettingsCommand = new RelayCommand(OpenSettings);")
            .And.Contain("internal Func<bool> OpenVault { get; set; } = () => OrchestratorVaultSettings.OpenInVault();"));
    }

    [Test]
    public void The_old_settings_panel_is_gone()
    {
        var wpf = typeof(MindAttic.Orchestrator.Wpf.ThemeChoice).Assembly;
        Assert.That(wpf.GetType("MindAttic.Orchestrator.Wpf.ViewModels.SettingsViewModel"), Is.Null);
        Assert.That(File.Exists(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Wpf", "ViewModels", "SettingsViewModel.cs")), Is.False);
        Assert.That(typeof(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel).GetProperty("Settings"), Is.Null);
        Assert.That(typeof(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel).GetProperty("ToggleSettingsCommand"), Is.Null);
    }

    [Test]
    public void The_run_script_writes_the_settings_manifest_after_installing()
    {
        var run = File.ReadAllText(Path.Combine(RepoRoot(), "run.ps1"));
        Assert.That(run, Does.Contain("& $cliExe --write-settings-manifest"));
        var cli = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MindAttic.Orchestrator.Cli", "Program.cs"));
        Assert.That(cli, Does.Contain("OrchestratorSettingsManifest.TryRun(args, Console.Out, out var manifestExit)"));
    }

    private static string RepoRoot()
    {
        var root = TestContext.CurrentContext.TestDirectory;
        while (!Path.Exists(Path.Combine(root, ".git"))) root = Path.GetDirectoryName(root) ?? throw new AssertionException("no repo root above the tests");
        return root;
    }
}
