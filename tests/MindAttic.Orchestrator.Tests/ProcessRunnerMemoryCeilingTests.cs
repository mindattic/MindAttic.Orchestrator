using System.Diagnostics;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A run's memory ceiling and the memory guard's way to end it (M.ORCH-T4312).</summary>
public sealed class ProcessRunnerMemoryCeilingTests
{
    private static readonly string[] Waits = ["/c", "ping", "-n", "60", "127.0.0.1"];

    [Test]
    public void A_run_past_its_ceiling_is_ended_and_says_how_much_it_held()
    {
        var runner = new ProcessRunner { EndLeftovers = true, MemoryCeilingBytes = 1, MemorySampleEvery = TimeSpan.FromMilliseconds(200) };
        var watch = Stopwatch.StartNew();
        var r = runner.Run("cmd.exe", Waits, TimeSpan.FromSeconds(50));
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(30)));
        Assert.That(r.StoppedFor, Does.Contain("past the 0.0 GB ceiling"));
        Assert.That(r.TimedOut, Is.True);
        Assert.That(r.Exited, Is.False);
    }

    [Test]
    public void A_run_under_its_ceiling_finishes()
    {
        var runner = new ProcessRunner { MemoryCeilingBytes = 64L * 1024 * 1024 * 1024, MemorySampleEvery = TimeSpan.FromMilliseconds(200) };
        var r = runner.Run("cmd.exe", ["/c", "echo", "done"], TimeSpan.FromSeconds(50));
        Assert.That(r.StoppedFor, Is.Null);
        Assert.That(r.TimedOut, Is.False);
        Assert.That(r.Output, Does.Contain("done"));
    }

    [Test]
    public void The_memory_guard_ends_a_reclaimable_run()
    {
        var runner = new ProcessRunner { EndLeftovers = true, Reclaimable = true };
        var run = Task.Run(() => runner.Run("cmd.exe", Waits, TimeSpan.FromSeconds(50)));
        string? ended = null;
        for (var i = 0; i < 100 && ended is null && !run.IsCompleted; i++)
        {
            Thread.Sleep(100);
            ended = ProcessRunner.EndReclaimable();
        }
        Assert.That(ended, Does.StartWith("ended the cmd /c run"));
        Assert.That(run.Wait(TimeSpan.FromSeconds(30)), Is.True);
        Assert.That(run.Result.StoppedFor, Is.EqualTo("the memory guard ended it to free memory"));
    }

    [Test]
    public void A_run_that_is_not_reclaimable_is_left_alone()
    {
        var runner = new ProcessRunner();
        var run = Task.Run(() => runner.Run("cmd.exe", ["/c", "ping", "-n", "3", "127.0.0.1"], TimeSpan.FromSeconds(50)));
        Thread.Sleep(500);
        Assert.That(ProcessRunner.EndReclaimable(), Is.Null);
        Assert.That(run.Wait(TimeSpan.FromSeconds(30)), Is.True);
        Assert.That(run.Result.StoppedFor, Is.Null);
    }
}
