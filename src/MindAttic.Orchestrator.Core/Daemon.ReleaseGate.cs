using MindAttic.Orchestrator.Release;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using Serilog.Events;

namespace MindAttic.Orchestrator;

public sealed partial class Daemon
{
    private ReleaseGateRunner? releaseGate;
    private volatile bool releaseGateSuiteRunning;

    /// <summary>
    /// The release gate's steps 2 and 3 (M.ORCH-T2753): once per new candidate set, a clean Release build of every core app at
    /// its candidate commit and the schema checks, no LLM, by the daemon that runs the main-line suites (<paramref name="mayStart"/>,
    /// the one lease), never while one of those runs or the machine is held. A finished run is recorded whoever holds the lease.
    /// </summary>
    private void RunReleaseGate(bool mayStart, bool suiteRunning, OrchestratorSettings s, string workspaceRoot)
    {
        releaseGateSuiteRunning = suiteRunning;
        try
        {
            var gate = releaseGate ??= new ReleaseGateRunner(store)
            {
                Held = () => MachineHeld() ?? (releaseGateSuiteRunning ? "a main-line suite is running" : null),
            };
            gate.Timeout = MainlineTests.TimeoutOf(s);
            foreach (var line in gate.Tick(workspaceRoot, s.WorktreeRoot, DateTime.UtcNow, mayStart))
                Say(line.Warn ? LogEventLevel.Warning : LogEventLevel.Information, line.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Data.Common.DbException)
        {
            Say(LogEventLevel.Warning, $"release gate: {ex.Message}");
        }
    }
}
