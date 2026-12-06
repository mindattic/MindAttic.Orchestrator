using System.Globalization;
using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Health;

namespace MindAttic.Orchestrator.Soak;

/// <summary>The lines a soak is judged by: the leak settings (<see cref="Settings.OrchestratorSettings.LeakGrowthMbPerDay"/>,
/// <see cref="Settings.OrchestratorSettings.LeakGrowthHandlesPerDay"/>; 0 turns that test off) and how long a process must be
/// sampled to count as long-running and have its growth read.</summary>
public sealed record SoakLimits(double LeakMbPerDay, double LeakHandlesPerDay, TimeSpan LongRunning)
{
    /// <summary>The default shortest span a process's samples must cover to be judged for a leak.</summary>
    public static readonly TimeSpan DefaultLongRunning = TimeSpan.FromHours(1);
}

/// <summary>A soak's outcome: passed, or each reason it failed; and a line per process judged.</summary>
public sealed record SoakOutcome(IReadOnlyList<string> Failures, IReadOnlyList<string> Notes)
{
    public bool Passed => Failures.Count == 0;

    /// <summary>The process exit code: 0 passed, 2 failed.</summary>
    public int ExitCode => Passed ? 0 : 2;
}

/// <summary>
/// The soak's verdict from its CSV (M.ORCH-T3152), pure: it fails when any node sample reached
/// <see cref="MemoryLevel.Emergency"/>, or when a long-running process (sampled over at least <see cref="SoakLimits.LongRunning"/>)
/// grew its private MB or handles at or past the leak settings' line per day (<see cref="LeakTrend"/>'s least-squares slope).
/// </summary>
public static class SoakVerdict
{
    public static SoakOutcome Judge(IReadOnlyList<SoakRow> rows, SoakLimits limits)
    {
        var failures = new List<string>();
        var notes = new List<string>();

        var emergency = rows.Where(r => r.Subject == SoakCsv.Node && r.Metric == SoakCsv.Level && r.Value >= (int)MemoryLevel.Emergency)
            .OrderBy(r => r.TimeUtc).ToList();
        if (emergency.Count > 0)
            failures.Add($"the node crossed its emergency line {emergency.Count} time(s), first at {emergency[0].TimeUtc.ToString("u", CultureInfo.InvariantCulture)}");

        foreach (var group in rows.Where(r => r.Subject != SoakCsv.Node).GroupBy(r => r.Subject, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var (metric, unit, line) in new[] { (SoakCsv.PrivateMb, "MB/day", limits.LeakMbPerDay), (SoakCsv.Handles, "handles/day", limits.LeakHandlesPerDay) })
            {
                var points = group.Where(r => r.Metric == metric).Select(r => (r.TimeUtc, r.Value)).OrderBy(p => p.TimeUtc).ToList();
                if (points.Count < 2 || points[^1].TimeUtc - points[0].TimeUtc < limits.LongRunning) continue;
                if (LeakTrend.SlopePerDay(points, limits.LongRunning) is not { } slope) continue;
                var said = $"{group.Key} {metric} {slope.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} {unit}";
                if (line > 0 && slope >= line * (1 - 1e-9))
                    failures.Add($"{said}, past the leak line {line.ToString("N0", CultureInfo.InvariantCulture)} {unit}");
                else
                    notes.Add(said);
            }
        }
        return new SoakOutcome(failures, notes);
    }
}
