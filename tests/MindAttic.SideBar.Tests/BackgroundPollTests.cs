using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>SideBar's polls (M.ORCH-T5539): the lowest priority thread, 20 seconds apart, never overlapped, and both from settings.</summary>
[NonParallelizable]
public sealed class BackgroundPollTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [TearDown]
    public void Defaults() => ActivityTunables.Apply(new());

    [Test]
    public void Polls_are_20_seconds_apart_at_the_lowest_priority_unless_set()
    {
        ActivityTunables.Apply(new());
        Assert.That(ActivityTunables.SideBarPoll, Is.EqualTo(TimeSpan.FromSeconds(20)));
        Assert.That(ActivityTunables.SideBarPollPriority, Is.EqualTo(ThreadPriority.Lowest));
        Assert.That(BackgroundPoll.AtLeast(TimeSpan.FromSeconds(5)), Is.EqualTo(TimeSpan.FromSeconds(20)));
        Assert.That(BackgroundPoll.AtLeast(TimeSpan.FromSeconds(30)), Is.EqualTo(TimeSpan.FromSeconds(30)));

        ActivityTunables.Apply(new() { SideBarPollSeconds = 45, SideBarPollPriority = "BelowNormal" });
        Assert.That(ActivityTunables.SideBarPoll, Is.EqualTo(TimeSpan.FromSeconds(45)));
        Assert.That(ActivityTunables.SideBarPollPriority, Is.EqualTo(ThreadPriority.BelowNormal));
    }

    [Test]
    public void The_first_pass_is_at_once_on_a_thread_of_the_set_priority_and_a_failed_one_is_contained()
    {
        ActivityTunables.Apply(new() { SideBarPollSeconds = 0.1 });
        using var second = new ManualResetEventSlim();
        var passes = 0;
        var priority = ThreadPriority.Normal;
        using var poll = new BackgroundPoll(() =>
        {
            priority = Thread.CurrentThread.Priority;
            if (Interlocked.Increment(ref passes) == 1) throw new InvalidOperationException("no");
            second.Set();
        });
        Assert.That(second.Wait(Soon), Is.True);
        Assert.That(priority, Is.EqualTo(ThreadPriority.Lowest));
    }

    [Test]
    public void Soon_runs_a_pass_that_was_an_interval_away()
    {
        ActivityTunables.Apply(new() { SideBarPollSeconds = 3600 });
        using var ran = new ManualResetEventSlim();
        using var poll = new BackgroundPoll(ran.Set, now: false);
        Assert.That(ran.IsSet, Is.False);
        poll.Soon();
        Assert.That(ran.Wait(Soon), Is.True);
    }
}
