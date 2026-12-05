using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Restart and move through the gateway (M.ORCH-T2842): the session's Launcher host (a child of its TermHost) is named,
/// else its folder, and the orchestrator CLI is run through seams only, never a real process.</summary>
public sealed class LauncherTargetTests
{
    private static readonly TermSessionRecord Session = new() { Id = "s1", HostPid = 100, Cwd = @"D:\Projects\Prose" };

    private static readonly Dictionary<int, (int Parent, string Exe)> Tree = new()
    {
        [100] = (1, "MindAttic.Orchestrator.TermHost.exe"),
        [200] = (100, "MindAttic.Launcher.exe"),
        [300] = (200, "claude.exe"),
        [400] = (100, "conhost.exe"),
    };

    [Test]
    public void The_target_is_the_launcher_under_the_termhost_else_the_folder()
    {
        Assert.That(LauncherTarget.Of(Session, Tree), Is.EqualTo("200"));
        Assert.That(LauncherTarget.Of(Session, new Dictionary<int, (int, string)>()), Is.EqualTo(@"D:\Projects\Prose"));
        Assert.That(LauncherTarget.Of(Session with { Cwd = null }, new Dictionary<int, (int, string)>()), Is.Null);
    }

    [Test]
    public async Task Restart_and_move_run_the_orchestrator_cli_on_the_target()
    {
        var runs = new List<string[]>();
        var launcher = new OrchestratorLauncher
        {
            Processes = () => Tree,
            RunRestart = (t, _) => { runs.Add(["restart", t]); return Task.FromResult((0, "ok")); },
            RunMove = (t, l, _) => { runs.Add(["move", t, "--account", l]); return Task.FromResult((1, "no")); },
        };

        Assert.That((await launcher.RestartAsync(Session)).Ok, Is.True);
        Assert.That((await launcher.MoveAsync(Session, "b@x.com")).Ok, Is.False);
        Assert.That(runs, Is.EqualTo(new[] { new[] { "restart", "200" }, new[] { "move", "200", "--account", "b@x.com" } }));
        Assert.That(TicketsRunner.MoveArguments("200", "b@x.com"), Is.EqualTo(new[] { "move", "200", "--account", "b@x.com" }));
        Assert.That((await NoLauncher.Instance.RestartAsync(Session)).NotSupported, Is.True);
        Assert.That((await NoLauncher.Instance.MoveAsync(Session, "b@x.com")).NotSupported, Is.True);
    }
}
