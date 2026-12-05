using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Tickets;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;
using NUnit.Framework;
using Serilog.Events;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3012: the feature gate runs off the daemon's tick, so its one-suite-at-a-time rule with the main-line tests is
/// kept by the start lock they share, not by tick order.</summary>
public sealed class FeatureGateTests
{
    private readonly TempDirs temps = new();
    private string dir = "";
    private string repo = "";
    private JsonStore store = null!;
    private readonly List<TaskCompletionSource<FeatureGate.Outcome>> runs = [];
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [SetUp]
    public void SetUp()
    {
        dir = temps.New();
        repo = Path.Combine(dir, "A");
        Directory.CreateDirectory(Path.Combine(repo, "docs"));
        File.WriteAllText(Path.Combine(repo, "docs", "USER_STORIES.md"),
            "---\ncode: A\n---\n\n# A\n\n## Tickets\n\n| ID | Date | Type | Status | Summary | Ref |\n|---|---|---|---|---|---|\n");
        using (var db = TicketsDb.Open(TicketsDb.DefaultPath(dir)))
        {
            db.Import([new Repo("A", repo)]);
            var container = db.Add("A", "feature", TicketRules.Open, "the branch", "");
            db.AddLabels(container.Id, [AssignedDispatch.GateLabel]);
            var task = db.Add("A", "chore", TicketRules.Open, "its one task", "");
            db.AddLink(task.Id, container.Id, TicketsDb.PartOf);
            db.Close(task.Id, TicketRules.Closed, "done");
        }
        store = new JsonStore(Path.Combine(dir, "store"));
        runs.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        temps.DeleteAll();
    }

    private FeatureGate Make(object startLock, Func<string?> held) => new(store)
    {
        MainlineOf = _ => "main",
        StartLock = startLock,
        Held = held,
        Spawn = _ =>
        {
            var run = new TaskCompletionSource<FeatureGate.Outcome>();
            runs.Add(run);
            return run.Task;
        },
    };

    private IReadOnlyList<MainlineTests.Line> Tick(FeatureGate gate, DateTime at) =>
        gate.Tick([("A", repo)], Path.Combine(dir, "wt"), () => TicketsDb.Open(TicketsDb.DefaultPath(dir)), at);

    [Test]
    public void A_suite_starts_only_under_the_start_lock_shared_with_the_main_line_tests()
    {
        var startLock = new object();
        var heldOutsideLock = false;
        var gate = Make(startLock, () => { heldOutsideLock |= !Monitor.IsEntered(startLock); return null; });

        Task<IReadOnlyList<MainlineTests.Line>> blocked;
        lock (startLock)
        {
            blocked = Task.Run(() => Tick(gate, Now));
            Assert.That(blocked.Wait(TimeSpan.FromMilliseconds(300)), Is.False, "the start waits while a main-line suite is being started");
            Assert.That(runs, Is.Empty);
        }
        Assert.That(blocked.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(runs, Has.Count.EqualTo(1));
        Assert.That(gate.Running, Is.Not.Null);
        Assert.That(heldOutsideLock, Is.False, "Held was only read under the lock");
    }

    [Test]
    public void A_main_line_suite_started_under_the_lock_holds_the_gate()
    {
        var startLock = new object();
        var mainRunning = false;
        var gate = Make(startLock, () => mainRunning ? "a main-line suite is running" : null);

        lock (startLock) mainRunning = true; // the main-line tests won the lock and recorded their run
        var lines = Tick(gate, Now);
        Assert.That(runs, Is.Empty);
        Assert.That(lines.Select(l => l.Text), Has.Some.Contains("holding").And.Contains("a main-line suite is running"));

        mainRunning = false;
        Tick(gate, Now.AddMinutes(5));
        Assert.That(runs, Has.Count.EqualTo(1), "it starts once the main-line suite is done");
    }

    [Test]
    public void A_repeated_read_failure_is_said_once_and_counted_on_recovery()
    {
        // M.ORCH-T3036: the mesh login failing every check was a warning a minute.
        var gate = Make(new object(), () => "held");
        var failure = "Login failed for user 'mesh_snowcrash'.";
        TicketsDb? Open() => failure is null ? TicketsDb.Open(TicketsDb.DefaultPath(dir)) : throw new InvalidOperationException(failure);
        IReadOnlyList<MainlineTests.Line> At(int minute) =>
            gate.Tick([("A", repo)], Path.Combine(dir, "wt"), Open, Now.AddMinutes(minute));

        var first = At(0);
        Assert.That(first.Single().Warn, Is.True);
        Assert.That(first.Single().Text, Does.Contain("couldn't read the gated tickets").And.Contain("mesh_snowcrash"));
        Assert.That(At(1), Is.Empty);
        Assert.That(At(2), Is.Empty);

        failure = "the network path was not found";
        Assert.That(At(3).Single().Text, Does.Contain("the network path was not found"), "a new message is said");
        Assert.That(At(4), Is.Empty);

        failure = null;
        var back = At(5);
        Assert.That(back.Select(l => l.Text), Has.Some.Contains("reading the gated tickets again").And.Contains("repeated 1 more time"));
        Assert.That(back.Where(l => l.Text.Contains("reading the gated tickets again")).Single().Warn, Is.False);
        Assert.That(At(6).Select(l => l.Text), Has.None.Contains("reading the gated tickets again"));
    }

    [Test]
    public void The_daemon_runs_the_feature_gate_off_its_tick()
    {
        var said = new List<(LogEventLevel Level, string Line)>();
        var daemon = new Daemon(store, (level, line) => { lock (said) said.Add((level, line)); });
        var mainTests = new MainlineTests(store);
        var snapshot = new Snapshot(Now, [], []);

        Assert.That(daemon.RunFeatureGateInBackground(mayStart: false, mainTests, snapshot, new OrchestratorSettings(), dir), Is.True);
        Assert.That(daemon.FeatureGatePass, Is.Not.Null);
        Assert.That(daemon.FeatureGatePass!.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(daemon.FeatureGatePass.IsFaulted, Is.False);
        Assert.That(said, Has.None.Matches<(LogEventLevel Level, string Line)>(x => x.Line.Contains("feature gate failed")));
    }
}
