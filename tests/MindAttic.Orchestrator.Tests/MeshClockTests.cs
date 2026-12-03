using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2638: the clock check. Mesh timing runs on the database clock; this warns when a machine's clock drifts off
/// it or either clock steps.</summary>
public sealed class MeshClockTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);

    [Test]
    public void Skew_ReadsThisMachineAtTheMidpointOfTheRoundTrip()
    {
        var db = DateTime.SpecifyKind(Now.AddSeconds(3), DateTimeKind.Unspecified);
        Assert.That(MeshClock.Skew(db, Now.AddSeconds(-1), Now.AddSeconds(1)), Is.EqualTo(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public void Judge_SaysNothingWithinTheLimit()
    {
        Assert.That(MeshClock.Judge(null, TimeSpan.FromSeconds(4), 5), Is.Null);
        Assert.That(MeshClock.Judge(TimeSpan.FromSeconds(-2), TimeSpan.FromSeconds(2), 5), Is.Null);
    }

    [Test]
    public void Judge_WarnsOnceWhileTheSkewStaysOver()
    {
        Assert.That(MeshClock.Judge(null, TimeSpan.FromSeconds(-8), 5), Does.Contain("off the shared database's"));
        Assert.That(MeshClock.Judge(TimeSpan.FromSeconds(-8), TimeSpan.FromSeconds(-8.5), 5), Is.Null);
        Assert.That(MeshClock.Judge(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5.5), 5), Does.Contain("off the shared database's"));
    }

    [Test]
    public void Judge_WarnsOnAStep()
    {
        var line = MeshClock.Judge(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(30), 5);
        Assert.That(line, Does.Contain("stepped"));
        Assert.That(MeshClock.Judge(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(0.1), 5), Does.Contain("stepped"));
    }

    [Test]
    public void Watch_ReadsWhenDue_AndHandsBackTheWarning()
    {
        var local = Now;
        var watch = new MeshClock.Watch(_ => () => Now.AddSeconds(60), () => local);
        var settings = new OrchestratorSettings { MeshDashboardReadSeconds = 30, MeshClockOffsetAlertSeconds = 5 };
        watch.Tick(settings, Now);
        watch.Wait();
        Assert.That(watch.Tick(settings, Now.AddSeconds(1)), Has.Count.EqualTo(1).And.Some.Matches<(bool Warn, string Line)>(l => l.Warn));
        watch.Tick(settings, Now.AddSeconds(31));
        watch.Wait();
        Assert.That(watch.Tick(settings, Now.AddSeconds(32)), Is.Empty);
    }

    [Test]
    public void Watch_DropsASlowRoundTrip()
    {
        var reads = 0;
        var watch = new MeshClock.Watch(_ => () => Now.AddSeconds(60), () => Now.AddSeconds(10 * reads++));
        watch.Pass(() => Now.AddSeconds(60), 5);
        Assert.That(watch.Tick(new OrchestratorSettings { MeshDashboardReadSeconds = 3600 }, DateTime.MinValue.AddSeconds(1)), Is.Empty);
    }

    [Test]
    public void Watch_DoesNothingOffTheMesh()
    {
        var watch = new MeshClock.Watch(_ => null, () => Now);
        Assert.That(watch.Tick(new OrchestratorSettings(), Now), Is.Empty);
    }
}
