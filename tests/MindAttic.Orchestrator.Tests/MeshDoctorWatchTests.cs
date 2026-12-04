using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;
using static MindAttic.Orchestrator.Mesh.MeshDoctor;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2710: the daemon runs the mesh doctor every MeshDoctorIntervalMinutes and the dashboard lists what it found.</summary>
public sealed class MeshDoctorWatchTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
    private static readonly OrchestratorSettings Every10 = new() { MeshDoctorIntervalMinutes = 10 };

    private static readonly Check Relayed = new("ping omni", Verdict.Warn, "Relayed through DERP(nyc) in 80 ms: works but slower.", "Allow Tailscale through the VPN.");
    private static readonly Check Down = new("db mesh", Verdict.Fail, "It didn't open.", "Check the server.");
    private static readonly Check Fine = new("tailscale", Verdict.Ok, "Running.");

    [Test]
    public void Warnings_ListOnlyProblems_WithDetailAndFix()
    {
        var lines = Warnings([Fine, Relayed, Down]);
        Assert.That(lines, Has.Count.EqualTo(2));
        Assert.That(lines[0], Is.EqualTo("mesh doctor, ping omni warns: Relayed through DERP(nyc) in 80 ms: works but slower. Fix: Allow Tailscale through the VPN."));
        Assert.That(lines[1], Does.StartWith("mesh doctor, db mesh failed: It didn't open.").And.EndWith("Fix: Check the server."));
    }

    [Test]
    public void VerdictOf_ReadsWarnAndFailBack_AndNothingElse()
    {
        // M.ORCH-T2731: a warn is an orange warning under Mesh, only a fail is a red error, and workspace problems stay apart.
        Assert.That(VerdictOf(Warning(Relayed)), Is.EqualTo(Verdict.Warn));
        Assert.That(VerdictOf(Warning(Down)), Is.EqualTo(Verdict.Fail));
        Assert.That(VerdictOf(Warning(Down with { Detail = "It warns: slow." })), Is.EqualTo(Verdict.Fail));
        Assert.That(VerdictOf("API key spend: couldn't read the ledger"), Is.Null);
        Assert.That(VerdictOf("mesh doctor: the run itself failed: boom"), Is.Null);
    }

    [Test]
    public void Tick_RunsWhenDue_OnceAnInterval()
    {
        var runs = 0;
        var watch = new Watch(_ => () => { runs++; return [Fine]; });
        watch.Tick(Every10, Now);
        watch.Wait();
        watch.Tick(Every10, Now.AddMinutes(9));
        watch.Wait();
        Assert.That(runs, Is.EqualTo(1));
        watch.Tick(Every10, Now.AddMinutes(10));
        watch.Wait();
        Assert.That(runs, Is.EqualTo(2));
        Assert.That(watch.Last!.RanUtc, Is.EqualTo(Now.AddMinutes(10)));
    }

    [Test]
    public void Tick_DoesNothingOffTheMeshOrWhenOff()
    {
        var runs = 0;
        Func<IReadOnlyList<Check>> run = () => { runs++; return [Fine]; };
        new Watch(_ => null).Tick(Every10, Now);
        var off = new Watch(_ => run);
        off.Tick(new OrchestratorSettings { MeshDoctorIntervalMinutes = 0 }, Now);
        off.Wait();
        Assert.That(runs, Is.Zero);
        Assert.That(off.Last, Is.Null);
    }

    [Test]
    public void Pass_SavesTheResult_AndLogsAProblemOnceUntilItClears()
    {
        Result? saved = null;
        var watch = new Watch(save: r => saved = r);
        watch.Pass(() => [Fine, Relayed], Now);
        Assert.That(saved!.Checks, Has.Count.EqualTo(2));
        Assert.That(watch.Tick(new OrchestratorSettings { MeshDoctorIntervalMinutes = 0 }, Now), Has.Count.EqualTo(1).And.All.Matches<(bool Warn, string Line)>(l => l.Warn));

        watch.Pass(() => [Fine, Relayed with { Detail = "Relayed through DERP(nyc) in 95 ms: works but slower." }], Now.AddMinutes(10));
        Assert.That(watch.Tick(new OrchestratorSettings { MeshDoctorIntervalMinutes = 0 }, Now), Is.Empty);

        watch.Pass(() => [Fine], Now.AddMinutes(20));
        var cleared = watch.Tick(new OrchestratorSettings { MeshDoctorIntervalMinutes = 0 }, Now);
        Assert.That(cleared, Has.Count.EqualTo(1));
        Assert.That(cleared[0].Warn, Is.False);
    }

    [Test]
    public void Pass_ARunThatThrows_IsOneWarning_AndKeepsTheLastResult()
    {
        var watch = new Watch();
        watch.Pass(() => [Fine], Now);
        watch.Pass(() => throw new InvalidOperationException("boom"), Now.AddMinutes(10));
        Assert.That(watch.Last!.RanUtc, Is.EqualTo(Now));
        Assert.That(watch.Tick(new OrchestratorSettings { MeshDoctorIntervalMinutes = 0 }, Now), Has.Count.EqualTo(1).And.Some.Matches<(bool Warn, string Line)>(l => l.Warn && l.Line.Contains("boom")));
    }

    [Test]
    public void SavedWarnings_RoundTrip_AndGoQuietWhenStaleOrOff()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mesh-doctor-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, FileName);
            Save(path, new Result(Now, [Fine, Down]));
            Assert.That(SavedWarnings(path, 10, Now.AddMinutes(5)), Is.EqualTo(Warnings([Down])));
            Assert.That(SavedWarnings(path, 10, Now.AddMinutes(21)), Is.Empty);
            Assert.That(SavedWarnings(path, 0, Now), Is.Empty);
            Assert.That(SavedWarnings(Path.Combine(dir, "none.json"), 10, Now), Is.Empty);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
