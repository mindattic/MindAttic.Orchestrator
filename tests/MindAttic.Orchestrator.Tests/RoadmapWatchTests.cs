using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Plans;
using MindAttic.Tickets.Data;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Core reads the Roadmap itself (M.ORCH-T4022): the phases slice fills with no WPF feeding it, a read follows a moved
/// change version or a poke, and nothing else.</summary>
[TestFixture]
public sealed class RoadmapWatchTests
{
    private static readonly RoadmapTree Tree = new([
        new RoadmapRepo("Alpha", "MS-1", "Ship it", 1, 2, 3,
            [new RoadmapNode("A-1", "Alpha", "A-1 name", "", null, "epic", "open", "a@x.com", null, 0, [], 1, 2)]),
    ]);

    private static (RoadmapWatch Watch, PlansModel Plans, Func<int> Reads, Action<long> Move) NewWatch()
    {
        var plans = new PlansModel();
        var reads = 0;
        long version = 1;
        var watch = new RoadmapWatch(plans, new ThreadPoolUiScheduler(), "fixture", _ => { reads++; return Tree; }, _ => version);
        return (watch, plans, () => reads, v => version = v);
    }

    private static void WaitFor(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < until) Thread.Sleep(10);
        Assert.That(done(), Is.True);
    }

    [Test]
    public void The_first_read_fills_the_phases_slice_without_WPF()
    {
        var (watch, plans, _, _) = NewWatch();
        Assert.That(watch.Refresh(), Is.True);
        WaitFor(() => plans.PhasesSource.Value.Phases.Count == 1);
        var phase = plans.PhasesSource.Value.Phases[0];
        Assert.That(phase.Repo, Is.EqualTo("Alpha"));
        Assert.That(phase.Milestone, Is.EqualTo("Ship it"));
    }

    [Test]
    public void It_reads_again_only_when_the_version_moves_or_it_is_poked()
    {
        var (watch, _, reads, move) = NewWatch();
        watch.Refresh();
        Assert.That(watch.Refresh(), Is.False);
        move(2);
        Assert.That(watch.Refresh(), Is.True);
        watch.Poke();
        Assert.That(watch.Refresh(), Is.True);
        Assert.That(reads(), Is.EqualTo(3));
    }

    [Test]
    public void The_watch_reads_on_its_own_and_follows_a_poke()
    {
        var plans = new PlansModel();
        var reads = 0;
        var watch = new RoadmapWatch(plans, new ThreadPoolUiScheduler(), "fixture", _ => { Interlocked.Increment(ref reads); return Tree; }, _ => 1)
        {
            Every = TimeSpan.FromHours(1),
        };
        using var stop = new CancellationTokenSource();
        _ = watch.WatchAsync(stop.Token);
        WaitFor(() => plans.PhasesSource.Value.Phases.Count == 1 && Volatile.Read(ref reads) == 1);
        watch.Poke();
        WaitFor(() => Volatile.Read(ref reads) == 2);
        stop.Cancel();
    }
}
