using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>cmd.broadcast.pause (M.ORCH-T4035): it pauses and resumes one CLI and all, as WPF's banner does, and the broadcast
/// slice shows it.</summary>
[TestFixture]
public sealed class BroadcastPauseTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    [Test]
    public void One_CLI_pauses_and_resumes()
    {
        var broadcast = new BroadcastPause(temps.New());

        Assert.That(broadcast.Pause(new PauseBroadcastCommand("ABC")), Is.True);
        Assert.That(broadcast.Source.Value, Is.EqualTo(new BroadcastSlice(false, ["abc"])).Using<BroadcastSlice>(Same));

        Assert.That(broadcast.Pause(new PauseBroadcastCommand("abc", Paused: false)), Is.True);
        Assert.That(broadcast.Source.Value.Paused, Is.Empty);
    }

    [Test]
    public void All_pause_and_resuming_one_resumes_all()
    {
        var dir = temps.New();
        var broadcast = new BroadcastPause(dir);

        Assert.That(broadcast.Pause(new PauseBroadcastCommand(All: true)), Is.True);
        Assert.That(new BroadcastPause(dir).Source.Value.PauseAll, Is.True);

        Assert.That(broadcast.Pause(new PauseBroadcastCommand("abc", Paused: false)), Is.True);
        Assert.That(broadcast.Source.Value.PauseAll, Is.False);
    }

    [Test]
    public async Task The_command_needs_a_session_or_all()
    {
        var commands = new DashboardCommands();
        BroadcastPause.Add(commands, new BroadcastPause(temps.New()));

        Assert.That((await commands.InvokeAsync(PauseBroadcastCommand.Name, new PauseBroadcastCommand())).Ok, Is.False);
        Assert.That((await commands.InvokeAsync(PauseBroadcastCommand.Name, new PauseBroadcastCommand(All: true))).Ok, Is.True);
    }

    private static bool Same(BroadcastSlice a, BroadcastSlice b) => a.PauseAll == b.PauseAll && a.Paused.SequenceEqual(b.Paused);
}
