namespace MindAttic.Orchestrator.Settings;

/// <summary>
/// The scheduling and ticket limits that were constants, each a Vault setting (M.ORCH-T3234): applied whenever
/// <see cref="JsonStore"/> loads the settings (as <see cref="Sessions.SessionTimings"/>), so the CLI, the daemon and the dashboard
/// all run on the saved values; until then, the settings' defaults. A value that isn't positive reads as its default.
/// </summary>
public static class SchedulingTunables
{
    private static OrchestratorSettings settings = new();

    /// <summary>Takes the limits from <paramref name="s"/>.</summary>
    public static void Apply(OrchestratorSettings s) => settings = s;

    /// <summary><see cref="OrchestratorSettings.UnderTargetPercent"/>.</summary>
    public static double UnderTargetPercent => Positive(settings.UnderTargetPercent, OrchestratorSettings.DefaultUnderTargetPercent);

    /// <summary><see cref="OrchestratorSettings.MilestoneForecastWindowDays"/>.</summary>
    public static int MilestoneWindowDays => (int)Positive(settings.MilestoneForecastWindowDays, OrchestratorSettings.DefaultMilestoneForecastWindowDays);

    /// <summary><see cref="OrchestratorSettings.MilestoneForecastSlipMargin"/>.</summary>
    public static double MilestoneSlipMargin => settings.MilestoneForecastSlipMargin >= 0 ? settings.MilestoneForecastSlipMargin : OrchestratorSettings.DefaultMilestoneForecastSlipMargin;

    /// <summary><see cref="OrchestratorSettings.WorkUnitsMinSuggestBasis"/>.</summary>
    public static int WorkUnitsMinSuggestBasis => (int)Positive(settings.WorkUnitsMinSuggestBasis, OrchestratorSettings.DefaultWorkUnitsMinSuggestBasis);

    /// <summary><see cref="OrchestratorSettings.TicketCostsMinBasis"/>.</summary>
    public static int TicketCostsMinBasis => (int)Positive(settings.TicketCostsMinBasis, OrchestratorSettings.DefaultTicketCostsMinBasis);

    /// <summary><see cref="OrchestratorSettings.BranchTestMaxNamedFailures"/>.</summary>
    public static int BranchTestMaxNamedFailures => (int)Positive(settings.BranchTestMaxNamedFailures, OrchestratorSettings.DefaultBranchTestMaxNamedFailures);

    /// <summary><see cref="OrchestratorSettings.MainTestsMaxIncomplete"/>.</summary>
    public static int MainTestsMaxIncomplete => (int)Positive(settings.MainTestsMaxIncomplete, OrchestratorSettings.DefaultMainTestsMaxIncomplete);

    /// <summary><see cref="OrchestratorSettings.OrphanWatchMaxPaths"/>.</summary>
    public static int OrphanWatchMaxPaths => (int)Positive(settings.OrphanWatchMaxPaths, OrchestratorSettings.DefaultOrphanWatchMaxPaths);

    /// <summary><see cref="OrchestratorSettings.ClosedTicketMaxHistoryReads"/>.</summary>
    public static int ClosedTicketMaxHistoryReads => (int)Positive(settings.ClosedTicketMaxHistoryReads, OrchestratorSettings.DefaultClosedTicketMaxHistoryReads);

    /// <summary><see cref="OrchestratorSettings.TicketActivityFeedBatch"/>.</summary>
    public static int TicketActivityFeedBatch => (int)Positive(settings.TicketActivityFeedBatch, OrchestratorSettings.DefaultTicketActivityFeedBatch);

    private static double Positive(double value, double fallback) => value > 0 ? value : fallback;
}
