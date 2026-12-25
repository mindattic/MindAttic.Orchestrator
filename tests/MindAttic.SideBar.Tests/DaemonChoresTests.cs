using MindAttic.SideBar.Settings;
using NUnit.Framework;
using Serilog.Events;

namespace MindAttic.SideBar.Tests;

/// <summary>The slow chores off the daemon's tick (M.ORCH-T2969, M.ORCH-T4997): one that throws is logged without ending the others,
/// and none overlaps itself.</summary>
public sealed class DaemonChoresTests
{
    private string dir = null!;
    private readonly List<(LogEventLevel Level, string Line)> said = [];

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-chores-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        said.Clear();
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }

    private DataSync MakeSync() =>
        new(new JsonStore(Path.Combine(dir, "store")), (level, line, _) => { lock (said) said.Add((level, line)); }, TimeSpan.FromSeconds(15));

    [Test]
    public void A_data_sync_chore_that_throws_is_logged_once_and_the_next_one_still_runs()
    {
        using var sync = MakeSync();
        void Fails() => throw new InvalidOperationException("the index is locked");
        int Warnings() => said.Count(x => x.Level == LogEventLevel.Warning && x.Line.Contains("tickets db sync failed") && x.Line.Contains("the index is locked"));

        Assert.That(sync.RunChore("tickets db sync", Fails), Is.False);
        Assert.That(sync.RunChore("tickets db sync", Fails), Is.False);
        Assert.That(Warnings(), Is.EqualTo(1), "the same failure isn't said every pass");
        var ran = false;
        Assert.That(sync.RunChore("SQL Server mirror", () => ran = true), Is.True);
        Assert.That(ran, Is.True);

        Assert.That(sync.RunChore("tickets db sync", () => { }), Is.True);
        sync.RunChore("tickets db sync", Fails);
        Assert.That(Warnings(), Is.EqualTo(2), "failing again after it worked is said again");
    }

    [Test]
    public void The_data_sync_stops_before_its_first_tick_and_lets_its_lease_go()
    {
        var sync = MakeSync();
        sync.Start();
        Assert.That(sync.Owns(), Is.True);
        sync.Dispose();
        Assert.That(sync.Owns(), Is.False);
        using var next = MakeSync();
        Assert.That(next.Owns(), Is.True);
    }

    [Test]
    public void A_background_chore_runs_single_flight()
    {
        using var release = new ManualResetEventSlim();
        var chore = new Daemon.BackgroundChore("test chore", (level, line) => { lock (said) said.Add((level, line)); });
        var runs = 0;

        Assert.That(chore.Start(() => { Interlocked.Increment(ref runs); release.Wait(TimeSpan.FromSeconds(30)); }), Is.True);
        Assert.That(chore.Start(() => Interlocked.Increment(ref runs)), Is.False);
        Assert.That(chore.Running, Is.True);
        release.Set();
        Assert.That(chore.Pass!.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(chore.Start(() => Interlocked.Increment(ref runs)), Is.True);
        chore.Pass!.Wait(TimeSpan.FromSeconds(10));
        Assert.That(runs, Is.EqualTo(2));
    }
}
