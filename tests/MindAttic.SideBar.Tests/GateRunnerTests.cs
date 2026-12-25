using MindAttic.SideBar.Settings;
using NUnit.Framework;
using Serilog.Events;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T4995: the repo gates' own thread and lease. A gate that throws, runs long or hangs costs only itself, and nothing
/// starts without the lease.</summary>
public sealed class GateRunnerTests
{
    private readonly TempDirs temps = new();
    private JsonStore store = null!;
    private readonly List<(LogEventLevel Level, string Line)> said = [];

    [SetUp]
    public void SetUp()
    {
        store = new JsonStore(Path.Combine(temps.New(), "store"));
        said.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        temps.DeleteAll();
    }

    private GateRunner Make(double stepWaitSeconds = 30) =>
        new(store, (level, line, _) => { lock (said) said.Add((level, line)); }, TimeSpan.FromMilliseconds(50))
        {
            StepWaitOverride = TimeSpan.FromSeconds(stepWaitSeconds), StopWaitOverride = TimeSpan.FromSeconds(1), MachineHeld = _ => "a test holds the machine",
        };

    private int Said(string text) { lock (said) return said.Count(x => x.Line.Contains(text)); }

    private static void Finish(GateRunner.Lane lane) => Assert.That(lane.Step!.Wait(TimeSpan.FromSeconds(10)), Is.True);

    [Test]
    public void A_gate_that_throws_is_said_once_and_the_next_one_still_runs()
    {
        using var gates = Make();
        var bad = new GateRunner.Lane("bad gate", waited: true);
        var good = new GateRunner.Lane("good gate", waited: true);
        var ran = false;

        gates.Step(bad, () => throw new NullReferenceException("nothing there"));
        gates.Step(bad, () => throw new NullReferenceException("nothing there"));
        gates.Step(good, () => ran = true);

        Assert.That(ran, Is.True);
        Assert.That(Said("bad gate failed"), Is.EqualTo(1), "the same failure isn't said every pass");
        Assert.That(bad.Last.Error, Is.EqualTo("nothing there"));
        gates.Step(bad, () => { });
        Assert.That(bad.Last.Error, Is.Null);
    }

    [Test]
    public void A_gate_past_its_wait_holds_up_no_other_and_never_overlaps_itself()
    {
        using var release = new ManualResetEventSlim();
        using var gates = Make(stepWaitSeconds: 0.05);
        var slow = new GateRunner.Lane("slow gate", waited: true);
        var other = new GateRunner.Lane("other gate", waited: true);
        var runs = 0;

        Assert.That(gates.Step(slow, () => { Interlocked.Increment(ref runs); release.Wait(TimeSpan.FromSeconds(30)); }), Is.True);
        Assert.That(slow.Late, Is.True);
        Assert.That(gates.Step(slow, () => Interlocked.Increment(ref runs)), Is.False);
        Assert.That(gates.Step(other, () => { }), Is.True);
        release.Set();
        Finish(slow);
        Assert.That(slow.Late, Is.False);
        Assert.That(runs, Is.EqualTo(1));
    }

    [Test]
    public void Only_the_lease_holder_starts_a_run()
    {
        using var first = Make();
        using var second = Make();
        Assert.That(first.MayStart(), Is.True);
        Assert.That(second.MayStart(), Is.False);
        Assert.That(first.Spawn(() => 7).Result, Is.EqualTo(7));
        Assert.That(() => second.Spawn(() => 7), Throws.InvalidOperationException);
    }

    [Test]
    public void A_runner_that_stops_keeps_the_lease_until_its_runs_have_ended()
    {
        using var release = new ManualResetEventSlim();
        var first = Make();
        var run = first.Spawn(() => release.Wait(TimeSpan.FromSeconds(30)));
        first.Dispose();
        using var second = Make();
        Assert.That(second.MayStart(), Is.False, "the first one's suite still runs");
        release.Set();
        Assert.That(run.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(() => second.MayStart(), Is.True.After(10_000, 50));
    }

    [Test]
    public void A_hung_gate_gives_the_lease_up_to_another_daemon()
    {
        using var release = new ManualResetEventSlim();
        using var first = Make(stepWaitSeconds: 0.05);
        using var second = Make();
        Assert.That(first.MayStart(), Is.True);
        var hung = first.Lanes[0];
        first.Step(hung, () => release.Wait(TimeSpan.FromSeconds(30)));

        first.LetGoIfHung(DateTime.UtcNow);
        Assert.That(second.MayStart(), Is.False, "not hung yet");
        first.LetGoIfHung(DateTime.UtcNow + first.HungAfter);
        Assert.That(Said("looks hung"), Is.EqualTo(1));
        Assert.That(second.MayStart(), Is.True);
        Assert.That(first.MayStart(), Is.False);
        release.Set();
        Finish(hung);
    }

    [Test]
    public void The_started_runner_does_a_pass_keeps_its_status_and_stops()
    {
        var gates = Make();
        gates.Start();
        gates.Offer(new(new Snapshot(DateTime.UtcNow, [], []), OrchestratorOptions.Load(store) with { WorkspaceRoot = store.Directory }));
        Assert.That(() => GateRunnerStatus.Load(store.Db)?.Gates.Count, Is.EqualTo(6).After(20_000, 100));
        gates.Dispose();
        Assert.That(Said("gates: a pass failed"), Is.EqualTo(0));
        Assert.That(Said("feature gate failed"), Is.EqualTo(0));
        using var next = Make();
        Assert.That(next.MayStart(), Is.True);
    }
}
