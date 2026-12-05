using MindAttic.Orchestrator.Health;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2035: the health probes grade their readings against lines read from the settings.</summary>
public sealed class HealthThresholdsTests
{
    [Test]
    public void Probes_grade_against_the_lines_the_settings_hold()
    {
        var t = HealthThresholds.Of(new OrchestratorSettings() with { HealthCommitDegradedPercent = 50, HealthCommitUnhealthyPercent = 70 });
        Assert.That(t.Grade(HealthCheck.CommitPercent, 49), Is.EqualTo(HealthGrade.Healthy));
        Assert.That(t.Grade(HealthCheck.CommitPercent, 50), Is.EqualTo(HealthGrade.Degraded));
        Assert.That(t.Grade(HealthCheck.CommitPercent, 100), Is.EqualTo(HealthGrade.Unhealthy));
    }

    [Test]
    public void Free_space_checks_grade_worse_as_the_reading_falls()
    {
        var t = HealthThresholds.Default;
        Assert.That(t.Grade(HealthCheck.RamFreeGb, 8), Is.EqualTo(HealthGrade.Healthy));
        Assert.That(t.Grade(HealthCheck.RamFreeGb, 3), Is.EqualTo(HealthGrade.Degraded));
        Assert.That(t.Grade(HealthCheck.RamFreeGb, 1), Is.EqualTo(HealthGrade.Unhealthy));
        Assert.That(t.Grade(HealthCheck.DiskFreeGb, 4), Is.EqualTo(HealthGrade.Unhealthy));
        Assert.That(t.Grade(HealthCheck.LinkLatencyMs, double.NaN), Is.EqualTo(HealthGrade.Healthy));
    }

    [Test]
    public void Misordered_lines_are_a_problem_the_cli_refuses()
    {
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings()), Is.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthCommitDegradedPercent = 99, HealthCommitUnhealthyPercent = 90 }), Is.Not.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthRamUnhealthyGb = 8 }), Is.Not.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthLearnPercentile = 100 }), Is.Not.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthLearnPercentile = 40 }), Is.Not.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthLearnChangesKept = 0 }), Is.Not.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthTickDegradedSeconds = 200 }), Is.Not.Null);
        Assert.That(HealthThresholds.Problem(new OrchestratorSettings() with { HealthTickDegradedSeconds = 0 }), Is.Not.Null);
    }
}
