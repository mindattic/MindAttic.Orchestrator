using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Platform.Machine;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3955: the memory guard reaches every level from a Linux reading, judged by free RAM alone (no commit limit).</summary>
public sealed class MemoryGuardLinuxTests
{
    // Awake at any RAM in use, so the free-RAM lines decide.
    private static readonly OrchestratorSettings S = new() { MemoryGuardStartPercent = 0 };

    private static MemoryReading FromMeminfo(double availableGb)
    {
        const long totalKb = 16L * 1024 * 1024;
        var text = $"MemTotal:       {totalKb} kB\nMemFree:          123456 kB\nMemAvailable:   {(long)(availableGb * 1024 * 1024)} kB\nSwapTotal:      0 kB\n";
        var m = LinuxReadings.ParseMeminfo(text)!;
        var commit = m.CommitGb is { } c && m.CommitLimitGb is { } l && l > 0 ? 100.0 * c / l : 0;
        // As NodeAdmission.ReadMachine builds it: no commit limit, so the commit never counts.
        return new MemoryReading(m.FreeGb, commit, CommitCounted: false, UsedPercent: m.UsedPercent);
    }

    [TestCase(8.0, MemoryLevel.Ok)]
    [TestCase(3.9, MemoryLevel.Tight)]
    [TestCase(1.9, MemoryLevel.Critical)]
    [TestCase(0.9, MemoryLevel.Emergency)]
    public void Each_level_from_a_linux_reading(double availableGb, MemoryLevel level) =>
        Assert.That(MemoryGuard.Judge(FromMeminfo(availableGb), S, margin: false).Level, Is.EqualTo(level));
}
