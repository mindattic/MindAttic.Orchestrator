using System.Diagnostics;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;
using Serilog.Events;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The slow chores off the daemon's tick (M.ORCH-T2969): a running tickets db sync doesn't hold the tick (allocate runs
/// beside it), never overlaps itself, and one that throws is logged without faulting the daemon.</summary>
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

    private sealed class BlockingRunner(ManualResetEventSlim release, Func<ProcessResult>? result = null) : IProcessRunner
    {
        public int Calls;
        public readonly ManualResetEventSlim Entered = new();

        public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout)
        {
            Interlocked.Increment(ref Calls);
            Entered.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return result?.Invoke() ?? new ProcessResult(0, "synced", "", false);
        }
    }

    private Daemon Make(IProcessRunner runner) =>
        new(new JsonStore(Path.Combine(dir, "store")), (level, line) => { lock (said) said.Add((level, line)); })
        {
            Runner = runner,
            SyncTimeout = TimeSpan.FromMinutes(2),
        };

    private string TicketsDb()
    {
        var path = Path.Combine(dir, "Tickets.db");
        File.WriteAllText(path, "x");
        return path;
    }

    [Test]
    public void A_running_tickets_db_sync_neither_holds_the_tick_nor_overlaps_itself()
    {
        using var release = new ManualResetEventSlim();
        var runner = new BlockingRunner(release);
        var daemon = Make(runner);
        var db = TicketsDb();

        var clock = Stopwatch.StartNew();
        Assert.That(daemon.SyncTicketsDbInBackground(db, dir), Is.True);
        Assert.That(runner.Entered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the sync started");
        // Back on the tick, and on to allocate, while the sync is still inside `tickets db sync`.
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "allocate didn't wait on the sync");
        Assert.That(daemon.TicketsDbSyncPass!.IsCompleted, Is.False);

        // The next tick, the sync still running: nothing new starts.
        Assert.That(daemon.SyncTicketsDbInBackground(db, dir), Is.False);
        release.Set();
        Assert.That(daemon.TicketsDbSyncPass!.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(runner.Calls, Is.EqualTo(1));
        Assert.That(said, Has.Some.Matches<(LogEventLevel Level, string Line)>(x => x.Line.Contains("tickets db sync: synced")));
    }

    [Test]
    public void A_tickets_db_sync_that_throws_is_logged_and_the_next_pass_may_start()
    {
        using var release = new ManualResetEventSlim(initialState: true);
        var daemon = Make(new BlockingRunner(release, () => throw new InvalidOperationException("the index is locked")));

        Assert.That(daemon.SyncTicketsDbInBackground(TicketsDb(), dir), Is.True);
        Assert.That(daemon.TicketsDbSyncPass!.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(daemon.TicketsDbSyncPass.IsFaulted, Is.False);
        Assert.That(said, Has.Some.Matches<(LogEventLevel Level, string Line)>(x =>
            x.Level == LogEventLevel.Warning && x.Line.Contains("tickets db sync failed") && x.Line.Contains("the index is locked")));
        Assert.That(daemon.SyncTicketsDbInBackground(TicketsDb(), dir), Is.True, "a failed pass doesn't wedge the chore");
        daemon.TicketsDbSyncPass!.Wait(TimeSpan.FromSeconds(10));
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
