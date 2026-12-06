using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Restart and move through the gateway (M.ORCH-T2842, M.ORCH-T3433): the session's TermHost pid is named, else its
/// folder, and the orchestrator CLI is run through seams only, never a real process.</summary>
public sealed class LauncherTargetTests
{
    private static readonly TermSessionRecord Session = new() { Id = "s1", HostPid = 100, Cwd = @"D:\Projects\Prose" };

    [Test]
    public void The_target_is_the_termhost_pid_else_the_folder()
    {
        Assert.That(OrchestratorLauncher.TargetOf(Session), Is.EqualTo("100"));
        Assert.That(OrchestratorLauncher.TargetOf(Session with { HostPid = 0 }), Is.EqualTo(@"D:\Projects\Prose"));
        Assert.That(OrchestratorLauncher.TargetOf(Session with { HostPid = 0, Cwd = null }), Is.Null);
    }

    [Test]
    public async Task Restart_and_move_run_the_orchestrator_cli_on_the_target()
    {
        var runs = new List<string[]>();
        var launcher = new OrchestratorLauncher
        {
            RunRestart = (t, _) => { runs.Add(["restart", t]); return Task.FromResult((0, "ok")); },
            RunMove = (t, l, _) => { runs.Add(["move", t, "--account", l]); return Task.FromResult((1, "no")); },
        };

        Assert.That((await launcher.RestartAsync(Session)).Ok, Is.True);
        Assert.That((await launcher.MoveAsync(Session, "b@x.com")).Ok, Is.False);
        Assert.That(runs, Is.EqualTo(new[] { new[] { "restart", "100" }, new[] { "move", "100", "--account", "b@x.com" } }));
        Assert.That(TicketsRunner.MoveArguments("100", "b@x.com"), Is.EqualTo(new[] { "move", "100", "--account", "b@x.com" }));
        Assert.That((await NoLauncher.Instance.RestartAsync(Session)).NotSupported, Is.True);
        Assert.That((await NoLauncher.Instance.MoveAsync(Session, "b@x.com")).NotSupported, Is.True);
    }
}
