using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The dashboard's root model runs on a thread-pool scheduler with no WPF (M.ORCH-T3679).</summary>
[TestFixture]
public sealed class DashboardModelTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel NewModel(IUiScheduler scheduler)
    {
        var dir = temps.New();
        return new DashboardModel(scheduler, new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
    }

    [Test]
    public void It_starts_and_stops_on_a_fake_scheduler()
    {
        var scheduler = new RecordingScheduler();
        var model = NewModel(scheduler);

        Assert.That(model.IsRunning, Is.False);
        model.Start();
        model.Start();
        Assert.That(model.IsRunning, Is.True);
        Assert.That(model.Scheduler, Is.SameAs(scheduler));
        Assert.That(model.Store.Directory, Does.StartWith(model.Aggregator.Options.WorkspaceRoot));

        model.Stop();
        model.Stop();
        Assert.That(model.IsRunning, Is.False);
        Assert.That(model.Lease.IsHeld, Is.False);
        Assert.Throws<InvalidOperationException>(model.Start);
    }

    [Test]
    public void Stopping_gives_the_lease_up()
    {
        var model = NewModel(new RecordingScheduler());
        model.Start();
        Assume.That(model.Lease.TryAcquire(), Is.True);

        model.Stop();

        Assert.That(model.Lease.IsHeld, Is.False);
    }

    [Test]
    public void The_shared_UI_state_is_made_once_over_the_models_store()
    {
        var model = NewModel(new RecordingScheduler());

        Assert.That(model.MeshUi, Is.SameAs(model.MeshUi));
        Assert.That(model.MeshUiOffline, Is.False);
    }

    [Test]
    public void The_model_is_the_dashboard_slice_source()
    {
        IUiSliceSource source = NewModel(new RecordingScheduler());

        Assert.That(source.StatePath, Is.EqualTo(Ui.Contract.OrchestratorStatePaths.Dashboard));
        Assert.That(source.Slice(), Is.EqualTo(new Ui.Contract.DashboardSlice(MeshUiOffline: false)));
    }

    [Test]
    public void The_thread_pool_scheduler_runs_work_in_order_one_at_a_time_and_survives_a_throw()
    {
        var scheduler = new ThreadPoolUiScheduler();
        var seen = new List<int>();
        var inside = 0;
        var overlapped = false;
        using var done = new ManualResetEventSlim();
        for (var i = 0; i < 200; i++)
        {
            var n = i;
            scheduler.Post(() =>
            {
                if (Interlocked.Increment(ref inside) > 1) overlapped = true;
                seen.Add(n);
                Interlocked.Decrement(ref inside);
                if (n == 50) throw new InvalidOperationException("contained");
            });
        }
        scheduler.PostIdle(done.Set);

        Assert.That(done.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(overlapped, Is.False);
        Assert.That(seen, Is.EqualTo(Enumerable.Range(0, 200)));
    }

    [Test]
    public void A_coalesced_run_posts_through_the_scheduler()
    {
        var scheduler = new RecordingScheduler();
        var runs = 0;
        var run = new CoalescedRun(scheduler.Post, () => runs++);

        run.Request();
        run.Request();
        scheduler.RunAll();

        Assert.That(runs, Is.EqualTo(1));
    }

    private sealed class RecordingScheduler : IUiScheduler
    {
        private readonly List<Action> posted = [];

        public void Post(Action work) => posted.Add(work);

        public void PostIdle(Action work) => posted.Add(work);

        public void RunAll()
        {
            var now = posted.ToArray();
            posted.Clear();
            foreach (var work in now) work();
        }
    }
}
