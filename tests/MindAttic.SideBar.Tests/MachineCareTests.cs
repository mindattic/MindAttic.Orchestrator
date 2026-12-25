using MindAttic.SideBar.Settings;
using NUnit.Framework;
using Serilog.Events;

namespace MindAttic.SideBar.Tests;

/// <summary>Machine care's jobs (M.ORCH-T4996): one that hangs or throws holds up no other and never reads as healthy, and what it
/// published goes stale by its own age.</summary>
public sealed class MachineCareTests
{
    private static readonly DateTime T0 = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Path.Combine(Path.GetTempPath(), "orch-machinecare-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private MachineCare Care(List<string> said) =>
        new(new JsonStore(dir), (LogEventLevel _, string line) => { lock (said) said.Add(line); }, (_, _, _) => { });

    [Test]
    public void A_job_that_hangs_holds_up_no_other_and_is_said_once()
    {
        var said = new List<string>();
        using var care = Care(said);
        using var release = new ManualResetEventSlim();
        var ran = 0;
        var stuck = new MachineCare.Job("stuck", _ => release.Wait()) { WithoutSettings = true };
        var fine = new MachineCare.Job("fine", _ => Interlocked.Increment(ref ran)) { WithoutSettings = true };

        care.Look([stuck, fine], T0);
        fine.Run!.Wait();
        care.Look([stuck, fine], T0.AddMinutes(11));
        fine.Run!.Wait();
        care.Look([stuck, fine], T0.AddMinutes(12));
        fine.Run!.Wait();

        Assert.That(ran, Is.EqualTo(3));
        Assert.That(stuck.State.Healthy, Is.False);
        Assert.That(fine.State.Healthy, Is.True);
        lock (said) Assert.That(said.Count(l => l.Contains("stuck is still running")), Is.EqualTo(1));
        release.Set();
        stuck.Run!.Wait();
        Assert.That(stuck.State.Healthy, Is.True);
    }

    [Test]
    public void A_job_that_throws_is_said_once_and_is_not_healthy_until_it_works()
    {
        var said = new List<string>();
        using var care = Care(said);
        var fail = true;
        var job = new MachineCare.Job("probe", _ => { if (fail) throw new IOException("no drive"); }) { WithoutSettings = true };
        for (var i = 0; i < 2; i++)
        {
            care.Look([job], T0.AddMinutes(i));
            job.Run!.Wait();
        }
        Assert.That(job.State.Healthy, Is.False);
        Assert.That(said.Count(l => l.Contains("no drive")), Is.EqualTo(1));

        fail = false;
        care.Look([job], T0.AddMinutes(2));
        job.Run!.Wait();
        Assert.That(job.State.Healthy, Is.True);
    }

    [Test]
    public void A_leased_job_waits_for_the_lease_and_one_that_needs_settings_for_them()
    {
        using var care = Care([]);
        var leased = new MachineCare.Job("leased", _ => { }) { WithoutSettings = true, Leased = true };
        var needy = new MachineCare.Job("needy", _ => { });
        care.Look([leased, needy], T0);
        Assert.That(leased.Run, Is.Null);
        Assert.That(needy.Run, Is.Null);
    }

    [Test]
    public void A_reading_goes_stale_by_its_own_age()
    {
        var readings = new MachineCareReadings(1, T0, 60) { Ram = new(new(8, 32, 75), T0.AddSeconds(-61)), Memory = new(null, T0) };
        Assert.That(readings.Fresh(readings.Ram, T0), Is.Null, "published now, read too long ago");
        Assert.That(readings.Fresh(readings.Memory, T0), Is.Not.Null);
    }

    [Test]
    public void The_readings_are_this_machines_own_row_and_come_back_as_kept()
    {
        Assert.That(OrchestratorDb.Volatile, Does.Contain(MachineCareReadings.StateName));
        var db = new JsonStore(dir).Db;
        new MachineCareReadings(1, T0, 60)
        {
            Ram = new(new(8, 32, 75), T0), Volumes = new([new("C:", "id", [], 10, 20, null)], T0), Cares = [new("drives", T0, null, null, false)],
        }.Save(db);
        var kept = MachineCareReadings.Load(db);
        Assert.That(kept?.Ram?.Value, Is.EqualTo(new RamReading(8, 32, 75)));
        Assert.That(kept?.Volumes?.Value[0].Letter, Is.EqualTo("C:"));
        Assert.That(kept?.Cares[0].Healthy, Is.True);
    }
}
