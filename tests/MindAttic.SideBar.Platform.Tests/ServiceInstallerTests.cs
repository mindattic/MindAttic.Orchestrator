using System.Runtime.Versioning;
using MindAttic.SideBar.Platform.Services;
using NUnit.Framework;

namespace MindAttic.SideBar.Platform.Tests;

/// <summary>M.ORCH-T3957: the Windows service installer runs the same schtasks commands and writes the same Run value as before.</summary>
[Platform("Win")]
[SupportedOSPlatform("windows")]
public class ServiceInstallerTests
{
    [Test]
    public void Schtasks_arguments_are_unchanged()
    {
        var calls = new List<string>();
        var tasks = new WindowsScheduledTasks((file, args) => { calls.Add(file + " " + string.Join(' ', args)); return 0; });

        Assert.That(tasks.JobExists("MindAttic.Scheduler.Daemon"), Is.True);
        Assert.That(tasks.RunJob("MindAttic.Scheduler.Daemon"), Is.True);
        tasks.EndJob("MindAttic Orchestrator");
        tasks.DeleteJob("MindAttic Orchestrator");

        Assert.That(calls, Is.EqualTo(new[]
        {
            "schtasks /Query /TN MindAttic.Scheduler.Daemon",
            "schtasks /Run /TN MindAttic.Scheduler.Daemon",
            "schtasks /End /TN MindAttic Orchestrator",
            "schtasks /Delete /TN MindAttic Orchestrator /F",
        }));
    }

    [Test]
    public void A_missing_job_reads_as_absent() =>
        Assert.That(new WindowsScheduledTasks((_, _) => 1).JobExists("nope"), Is.False);

    [Test]
    public void The_run_value_is_the_quoted_exe_and_its_arguments()
    {
        Assert.That(WindowsScheduledTasks.CommandLine(@"R:\Apps\MindAttic.Orchestrator\MindAttic.Orchestrator.Daemon.exe", ["--daemon"]),
            Is.EqualTo("\"R:\\Apps\\MindAttic.Orchestrator\\MindAttic.Orchestrator.Daemon.exe\" --daemon"));
        Assert.That(WindowsScheduledTasks.CommandLine(@"C:\x.exe", []), Is.EqualTo("\"C:\\x.exe\""));
    }
}
