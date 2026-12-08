using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using Serilog.Events;

namespace MindAttic.Orchestrator;

public sealed partial class Daemon
{
    private FeatureGate? featureGate;
    private BackgroundChore? featureGateChore;

    /// <summary>Taken by the main-line tests and the feature gate from reading whether the other runs until their own run is
    /// recorded (M.ORCH-T3012): with the gate off the tick, tick order no longer keeps their suites one at a time.</summary>
    private readonly object suiteStartLock = new();

    /// <summary>The feature gate's pass (null before the first), for the tests.</summary>
    internal Task? FeatureGatePass => featureGateChore?.Pass;

    /// <summary>
    /// <see cref="RunFeatureGate"/> on its own task (M.ORCH-T3012), its median 4 s off the tick. The lease is read here, on the
    /// tick's thread; a pass still running when the next tick comes starts nothing. Whether a pass started.
    /// </summary>
    internal bool RunFeatureGateInBackground(bool mayStart, MainlineTests mainTests, Snapshot snapshot, OrchestratorSettings s, string workspaceRoot) =>
        (featureGateChore ??= new("feature gate", (level, line) => Say(level, line))).Start(() => RunFeatureGate(mayStart, mainTests, snapshot, s, workspaceRoot));

    /// <summary>
    /// The feature test gate (M.ORCH-T2398): an owner-assigned branch whose tasks are all done gets its repo's full suite on main,
    /// no LLM, by the daemon that runs the main-line suites (<paramref name="mayStart"/>), never while one of those runs or the
    /// machine is held. Finished runs are reported whoever holds the lease.
    /// </summary>
    private void RunFeatureGate(bool mayStart, MainlineTests mainTests, Snapshot snapshot, OrchestratorSettings s, string workspaceRoot)
    {
        try
        {
            var gate = featureGate ??= new FeatureGate(store)
            {
                Held = () => MachineHeld() ?? (mainTests.Running.Count > 0 ? "a main-line suite is running" : null),
                StartLock = suiteStartLock,
            };
            gate.Timeout = OrchestratorSettings.MinutesSpan(s.FeatureGateTimeoutMinutes, MainlineTests.SuiteTimeout);
            gate.Runner = MainlineTests.RunnerOf(s);
            gate.CheckEvery = OrchestratorSettings.SecondsSpan(s.FeatureGateCheckSeconds, 5);
            gate.LockRetries = (int)Math.Clamp(s.MainTestsLockRetries, 0, 10);
            gate.LockRetryDelay = OrchestratorSettings.SecondsSpan(s.MainTestsLockRetrySeconds, 0);
            var repos = snapshot.Repos.Where(r => r.Path.Length > 0 && !r.Name.StartsWith('('))
                .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.First().Path));
            foreach (var line in gate.Tick(repos, s.WorktreeRoot, () => MindAttic.Tickets.Data.TicketsDb.OpenIfMigrated(workspaceRoot), DateTime.UtcNow, mayStart && s.MainTestsEnabled))
                Say(line.Warn ? LogEventLevel.Warning : LogEventLevel.Information, line.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"feature gate: {ex.Message}");
        }
    }
}
