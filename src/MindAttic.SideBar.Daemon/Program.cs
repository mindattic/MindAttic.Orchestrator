using MindAttic.SideBar;
using MindAttic.SideBar.Platform.Ipc;
using MindAttic.SideBar.Setup;

// MindAttic.Orchestrator.Daemon.exe (M.ORCH-T1942): the always-on loop, headless. Takes the daemon mutex and runs Core's Daemon
// until the process is stopped; exits at once (0) when this machine is a client of its host or another daemon holds the mutex.
// Arguments are ignored, so a forwarded "--daemon" works unchanged, except --install (M.ORCH-T4904): the install run that the WPF
// dashboard's --install was, with no dashboard (InstallRun), and then the process exits.

// Whoever started us (a scheduled job, a forwarder), run with the PATH a fresh logon gives: the daemon needs tickets, and every
// CliHost and CLI started from here inherits it (M.ORCH-T1314).
ProcessPath.Refresh();
OrchestratorLog.Start("Daemon");
var log = OrchestratorLog.For("Daemon");
AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Fatal(e.ExceptionObject as Exception, "Daemon crashed");
TaskScheduler.UnobservedTaskException += (_, e) => log.Error(e.Exception, "Unobserved task exception");
// Every CLI, git, dotnet and hook started from here inherits TEMP, so it goes under the temp root first (M.ORCH-T2219).
TempRootStartup.Enforce("Daemon");

try
{
    if (InstallRun.Wanted(args)) return InstallRun.Run(Environment.ProcessPath!, args);
    if (InstallRun.WantsUi(args)) return InstallRun.OpenUi();
    using var host = DaemonHost.Start();
    if (host is null) return 0;
    // Scheduler's job starts this below normal, with low disk and memory priority, and every CLI would inherit it (M.ORCH-T4999).
    if (NormalPriority.Restore() is { } raised) log.Information("{Raised:l}", raised);
    // The Engine API (M.ORCH-T5042): only the daemon holding the mutex serves it.
    await using var engine = await MindAttic.SideBar.Engine.EngineApi.StartAsync(log);
    // Installer.StopInstalledCopies signals this before it would kill us, so a planned stop logs its marker and a start with no
    // clean stop before it is an unexpected exit (health --week, M.ORCH-T2826).
    using var exit = new ManualResetEventSlim();
    using var exitListener = LocalSignal.Current.ListenLatched(Installer.DashboardExitEvent(Environment.ProcessId), exit.Set);
    log.Information(MindAttic.SideBar.Activity.HealthRecord.StartTemplate, Environment.ProcessId, Environment.ProcessPath);
    // The loop restarts itself when it fails, so this waits for good unless Daemon.Run ever returns or we are asked to exit.
    while (host.Loop.IsAlive)
        if (exit.Wait(TimeSpan.FromSeconds(5)))
        {
            log.Information(MindAttic.SideBar.Activity.HealthRecord.CleanStopTemplate, Environment.ProcessId);
            break;
        }
    return 0;
}
finally
{
    OrchestratorLog.Stop();
}
