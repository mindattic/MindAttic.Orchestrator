using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A tab's apply cut into turns of a frame at most (M.ORCH-T3013), so one slow tab doesn't hold a CLI's typing for
/// its whole apply.</summary>
public sealed class UiSlicesTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(16);

    private sealed class Clock
    {
        public TimeSpan Now;
        public TimeSpan Read() => Now;
    }

    private sealed class Label(List<string> log, string what) : IDisposable
    {
        public void Dispose() => log.Add($"end {what}");
    }

    [Test]
    public async Task The_turn_is_kept_until_the_budget_is_spent_then_given_up()
    {
        var clock = new Clock();
        var yields = 0;
        var slices = new UiSlices(Budget, () => { yields++; return Task.CompletedTask; }, clock.Read);

        clock.Now += TimeSpan.FromMilliseconds(10);
        await slices.Check();
        Assert.That(yields, Is.Zero, "10ms of a 16ms budget keeps the turn");

        clock.Now += TimeSpan.FromMilliseconds(6);
        await slices.Check();
        Assert.That(yields, Is.EqualTo(1), "the budget spent gives the turn up");

        clock.Now += TimeSpan.FromMilliseconds(15);
        await slices.Check();
        Assert.That(yields, Is.EqualTo(1), "the new turn has its own budget");
        Assert.That(slices.Yields, Is.EqualTo(1));
    }

    [Test]
    public async Task Each_step_runs_in_a_turn_no_longer_than_the_budget_plus_that_step()
    {
        var clock = new Clock();
        var turns = new List<TimeSpan>();
        var turnStart = TimeSpan.Zero;
        var slices = new UiSlices(Budget, () =>
        {
            turns.Add(clock.Now - turnStart);
            turnStart = clock.Now;
            return Task.CompletedTask;
        }, clock.Read);

        // A 231ms apply in 7ms steps.
        for (var i = 0; i < 33; i++)
        {
            clock.Now += TimeSpan.FromMilliseconds(7);
            await slices.Check();
        }

        Assert.That(turns, Is.Not.Empty);
        Assert.That(turns.Max(), Is.LessThan(Budget + TimeSpan.FromMilliseconds(7)));
    }

    [Test]
    public async Task Time_given_up_is_counted_apart_from_the_work()
    {
        var clock = new Clock();
        var slices = new UiSlices(Budget, () => { clock.Now += TimeSpan.FromMilliseconds(40); return Task.CompletedTask; }, clock.Read);

        clock.Now += TimeSpan.FromMilliseconds(20);
        await slices.Check();
        await slices.Yield();

        Assert.That(slices.Waited, Is.EqualTo(TimeSpan.FromMilliseconds(80)));
        Assert.That(slices.Yields, Is.EqualTo(2));
    }

    [Test]
    public async Task The_work_is_named_for_the_stall_probe_only_while_it_holds_the_turn()
    {
        var clock = new Clock();
        var log = new List<string>();
        var slices = new UiSlices(Budget, () => { log.Add("input"); return Task.CompletedTask; }, clock.Read,
            what => { log.Add($"begin {what}"); return new Label(log, what); });

        using (slices.Doing("tab Jordan"))
        {
            clock.Now += Budget;
            await slices.Check();
        }
        await slices.Yield();

        Assert.That(log, Is.EqualTo(new[] { "begin tab Jordan", "end tab Jordan", "input", "begin tab Jordan", "end tab Jordan", "input" }));
    }
}
