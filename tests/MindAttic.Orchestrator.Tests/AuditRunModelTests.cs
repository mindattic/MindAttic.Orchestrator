using MindAttic.Orchestrator.Audit;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The audit in Core (M.ORCH-T4078): the audit slice over a fixture run (drift, missing and duplicates), the last saved
/// report at start, a save that fails said beside the findings, and a failed run keeping the last findings.</summary>
public sealed class AuditRunModelTests
{
    private static readonly DateTime Ran = new(2026, 12, 8, 9, 30, 0, DateTimeKind.Utc);

    private static AuditReport Report() => new(Ran, TimeSpan.FromMilliseconds(1500), 3, 240,
        [new("AGENTS.md", "GTFO.EZ", @"D:\w\GTFO.EZ\AGENTS.md", @"D:\w\A\AGENTS.md", 2, 3, 2, 0.9), new("AGENTS.md", "Odd", @"D:\w\Odd\AGENTS.md", @"D:\w\A\AGENTS.md", 2, 3, 2, 0.1)],
        [new("MINDATTIC_AGENT.md", "Odd", 2, 3, @"D:\w\A\MINDATTIC_AGENT.md")],
        [new([new("A", @"src\Retry.cs", 40), new("B", @"lib\Retry.cs", 42), new("B", @"old\Retry.cs", 42)], false, 0.95, 38, "MindAttic.Helpers", true)]);

    [Test]
    public void A_run_publishes_drift_missing_and_duplicates_and_saves_the_report()
    {
        AuditReport? saved = null;
        var model = new AuditRunModel(_ => Report(), r => { saved = r; return null; }, () => null);
        Assert.That(model.Source.Value.RanUtc, Is.Null);

        Assert.That(model.Run(), Is.True);

        var slice = model.Source.Value;
        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.Not.Null);
            Assert.That(slice.RanUtc, Is.EqualTo("2026-12-08T09:30:00.0000000Z"));
            Assert.That((slice.TookMs, slice.ReposScanned, slice.FilesScanned), Is.EqualTo((1500L, 3L, 240L)));
            Assert.That((slice.Running, slice.Error), Is.EqualTo((false, (string?)null)));
            Assert.That(slice.Drift.Select(d => (d.Repo, d.Custom)), Is.EqualTo(new[] { ("GTFO.EZ", false), ("Odd", true) }));
            Assert.That(slice.Missing.Select(m => (m.File, m.Repo, m.HaveIt, m.Eligible)), Is.EqualTo(new[] { ("MINDATTIC_AGENT.md", "Odd", 2L, 3L) }));
            Assert.That(slice.Duplicates, Has.Count.EqualTo(1));
            Assert.That((slice.Duplicates[0].RepoCount, slice.Duplicates[0].Widespread, slice.Duplicates[0].SuggestedHome), Is.EqualTo((2L, true, "MindAttic.Helpers")));
            Assert.That(slice.Duplicates[0].Files.Select(f => f.Lines), Is.EqualTo(new[] { 40L, 42L, 42L }));
        });
    }

    [Test]
    public void Load_publishes_the_last_saved_report_and_none_leaves_it_never_run()
    {
        var none = new AuditRunModel(_ => Report(), _ => null, () => null);
        none.Load();
        Assert.That(none.Source.Value.RanUtc, Is.Null);

        var model = new AuditRunModel(_ => Report(), _ => null, Report);
        model.Load();
        Assert.That(model.Source.Value.Drift, Has.Count.EqualTo(2));
    }

    [Test]
    public void A_save_that_fails_is_said_beside_the_findings_and_a_failed_run_keeps_the_last()
    {
        var fail = false;
        var model = new AuditRunModel(_ => fail ? throw new InvalidOperationException("no workspace") : Report(), _ => "database is locked", () => null);
        model.Run();
        Assert.That(model.Source.Value.Error, Does.Contain("database is locked"));
        Assert.That(model.Source.Value.Missing, Has.Count.EqualTo(1));

        fail = true;
        model.Run();
        Assert.Multiple(() =>
        {
            Assert.That(model.Source.Value.Error, Is.EqualTo("no workspace"));
            Assert.That(model.Source.Value.Running, Is.False);
            Assert.That(model.Source.Value.Missing, Has.Count.EqualTo(1));
        });
    }
}
