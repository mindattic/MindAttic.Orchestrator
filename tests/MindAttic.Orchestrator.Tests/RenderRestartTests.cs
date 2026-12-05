using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Wpf.Services;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>The Desktop's restart after a render-thread failure (M.ORCH-T3041): at most RenderRestartMax restarts inside
/// RenderRestartWindowMinutes, kept on disk across the restarts, and a wait first while the commit charge is critical.</summary>
public sealed class RenderRestartTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 20, 17, 48, TimeSpan.Zero);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1), Wait = TimeSpan.FromSeconds(20);
    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "orch-test-render-restart-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private RenderRestart Guard() => new(Path.Combine(dir, "render-restarts.txt"));

    [Test]
    public void Restarts_while_under_the_limit_and_not_at_it()
    {
        var two = new[] { T0.AddMinutes(-50), T0.AddMinutes(-10) };
        Assert.Multiple(() =>
        {
            Assert.That(RenderRestart.Decide([], T0, 3, Hour, 50, 88, Wait).Restart, Is.True);
            Assert.That(RenderRestart.Decide(two, T0, 3, Hour, 50, 88, Wait).Restart, Is.True);
            var third = RenderRestart.Decide([.. two, T0.AddMinutes(-1)], T0, 3, Hour, 50, 88, Wait);
            Assert.That(third.Restart, Is.False);
            Assert.That(third.Why, Does.Contain("3 restart(s)"));
        });
    }

    [Test]
    public void Restarts_outside_the_window_no_longer_count()
    {
        var old = new[] { T0.AddMinutes(-61), T0.AddMinutes(-90), T0.AddMinutes(-120) };
        Assert.That(RenderRestart.Decide(old, T0, 3, Hour, 50, 88, Wait).Restart, Is.True);
        Assert.That(RenderRestart.Decide([.. old, T0.AddHours(2)], T0, 1, Hour, 50, 88, Wait).Restart, Is.False, "a time ahead of the clock counts");
    }

    [Test]
    public void Zero_never_restarts()
    {
        Assert.That(RenderRestart.Decide([], T0, 0, Hour, 50, 88, Wait).Restart, Is.False);
    }

    [Test]
    public void Waits_only_while_the_commit_charge_is_critical()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RenderRestart.Decide([], T0, 3, Hour, 87.9, 88, Wait).Delay, Is.EqualTo(TimeSpan.Zero));
            Assert.That(RenderRestart.Decide([], T0, 3, Hour, null, 88, Wait).Delay, Is.EqualTo(TimeSpan.Zero), "commit unread");
            Assert.That(RenderRestart.Decide([], T0, 3, Hour, 88, 88, Wait).Delay, Is.EqualTo(Wait));
            Assert.That(RenderRestart.Decide([], T0, 3, Hour, 97, 88, Wait).Delay, Is.EqualTo(Wait));
            Assert.That(RenderRestart.Decide([], T0, 3, Hour, 97, 88, TimeSpan.Zero).Delay, Is.EqualTo(TimeSpan.Zero));
        });
    }

    [Test]
    public void The_guard_stops_a_restart_loop_across_processes()
    {
        var s = new OrchestratorSettings { RenderRestartMax = 2, RenderRestartWindowMinutes = 60 };
        Assert.Multiple(() =>
        {
            Assert.That(Guard().Next(s, T0, 50).Restart, Is.True);
            Assert.That(Guard().Next(s, T0.AddMinutes(1), 50).Restart, Is.True);
            Assert.That(Guard().Next(s, T0.AddMinutes(2), 50).Restart, Is.False, "the third inside the hour");
            Assert.That(Guard().Load(), Has.Count.EqualTo(2), "a refused restart isn't recorded");
            Assert.That(Guard().Next(s, T0.AddSeconds(3630), 50).Restart, Is.True, "the first has left the window (the second, exactly an hour old at 61 min, would be out too)");
            Assert.That(Guard().Load(), Has.Count.EqualTo(2), "times outside the window are dropped");
        });
    }

    [Test]
    public void A_missing_or_garbled_file_is_no_restarts()
    {
        Assert.That(Guard().Load(), Is.Empty);
        File.WriteAllLines(Guard().Path, ["not a time", T0.ToString("O")]);
        Assert.That(Guard().Load(), Is.EqualTo(new[] { T0 }));
    }

    [Test]
    public void Settings_carry_the_critical_line_and_the_wait()
    {
        var s = new OrchestratorSettings { MemoryCriticalCommitPercent = 90, RenderRestartCommitWaitSeconds = 5 };
        Assert.That(Guard().Next(s, T0, 91).Delay, Is.EqualTo(TimeSpan.FromSeconds(5)));
        Assert.That(Guard().Next(s, T0.AddSeconds(1), 89).Delay, Is.EqualTo(TimeSpan.Zero));
    }
}
