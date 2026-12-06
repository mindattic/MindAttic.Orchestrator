namespace MindAttic.Orchestrator.Settings;

/// <summary>
/// The budget's history and calibration limits that were constants, each a Vault setting (M.ORCH-T3235): applied whenever
/// <see cref="JsonStore"/> loads the settings (as <see cref="Sessions.SessionTimings"/>), so the CLI, the daemon and the dashboard
/// all run on the saved values; until then, the settings' defaults. A value that isn't positive reads as its default.
/// </summary>
public static class BudgetTunables
{
    private static OrchestratorSettings settings = new();

    /// <summary>Takes the limits from <paramref name="s"/>.</summary>
    public static void Apply(OrchestratorSettings s) => settings = s;

    /// <summary><see cref="OrchestratorSettings.LimitCalibrationRecentHits"/>.</summary>
    public static int RecentHits => settings.LimitCalibrationRecentHits > 0 ? settings.LimitCalibrationRecentHits : OrchestratorSettings.DefaultLimitCalibrationRecentHits;

    /// <summary><see cref="OrchestratorSettings.PacePlanKeep"/>.</summary>
    public static int PacePlanKeep => settings.PacePlanKeep > 0 ? settings.PacePlanKeep : OrchestratorSettings.DefaultPacePlanKeep;

    /// <summary><see cref="OrchestratorSettings.PacePlanReach"/>.</summary>
    public static double PacePlanReach => settings.PacePlanReach >= 0 ? settings.PacePlanReach : OrchestratorSettings.DefaultPacePlanReach;

    /// <summary><see cref="OrchestratorSettings.LoginLockKeepLog"/>.</summary>
    public static int LoginLockKeepLog => settings.LoginLockKeepLog > 0 ? settings.LoginLockKeepLog : OrchestratorSettings.DefaultLoginLockKeepLog;

    /// <summary><see cref="OrchestratorSettings.WeeklyAllowanceKeepLog"/>.</summary>
    public static int WeeklyAllowanceKeepLog => settings.WeeklyAllowanceKeepLog > 0 ? settings.WeeklyAllowanceKeepLog : OrchestratorSettings.DefaultWeeklyAllowanceKeepLog;

    /// <summary><see cref="OrchestratorSettings.TicketCostsKeepDays"/>.</summary>
    public static TimeSpan TicketCostsKeep => TimeSpan.FromDays(settings.TicketCostsKeepDays > 0 ? settings.TicketCostsKeepDays : OrchestratorSettings.DefaultTicketCostsKeepDays);

    /// <summary><see cref="OrchestratorSettings.BudgetTurnCap"/>.</summary>
    public static long TurnCap => settings.BudgetTurnCap > 0 ? settings.BudgetTurnCap : OrchestratorSettings.DefaultBudgetTurnCap;

    /// <summary><see cref="OrchestratorSettings.ScreenUsageTailChars"/>.</summary>
    public static int ScreenUsageTailChars => settings.ScreenUsageTailChars > 0 ? settings.ScreenUsageTailChars : OrchestratorSettings.DefaultScreenUsageTailChars;
}
