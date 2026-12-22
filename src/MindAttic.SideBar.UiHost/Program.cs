using MindAttic.Components.Electron.Host;
using MindAttic.SideBar;
using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.UiHost;
using MindAttic.SideBar.UiHost.Chats;
using MindAttic.SideBar.UiHost.Term;

// MindAttic.Orchestrator.UiHost.exe (M.ORCH-T3643): the Electron dashboard's headless .NET host, one per machine and Windows
// user. Electron main starts it detached or reuses it through the kit's discovery file; it exits 0 at once when another one
// holds the kit's single-instance mutex, and the kit stops it once no client has been connected for UiHostIdleExitMinutes.
OrchestratorLog.Start(UiHostOptions.Component);
var log = OrchestratorLog.For(UiHostOptions.Component);
AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Fatal(e.ExceptionObject as Exception, "UiHost crashed");
TaskScheduler.UnobservedTaskException += (_, e) => log.Error(e.Exception, "Unobserved task exception");

try
{
    FlowRegistry.ProcessOptions = FlowOptions.ForSideBar;
    var builder = UiHostStartup.Configure(WebApplication.CreateBuilder(args), UiHostOptions.Load());
    // One ui edge per /ui connection (M.ORCH-T4122), fed from the kit's per-session counts.
    builder.Services.AddHostedService<UiSessionFlow>();
    await using var app = builder.Build();
    if (!app.Services.GetRequiredService<IElectronHostInfo>().IsPrimary)
    {
        log.Information("Another UiHost is running on this machine; this one exits");
        return 0;
    }

    // This process's edge on the app bus (M.ORCH-T4121), taken once before anything sends or follows.
    AppBusFlow.Use(AppBusFlow.UiHost, app.Services.GetService<FlowRegistry>());
    // Every frontend stands alone (M.ORCH-T4615): whichever one started this UiHost also gets the daemon (pacing, the hooks'
    // holds, the Gateway), as only the frozen WPF app did at its start. Off the startup path; a missing install is only logged.
    _ = Task.Run(() =>
    {
        try
        {
            var installer = new MindAttic.SideBar.Setup.Installer();
            if (!File.Exists(installer.InstalledDaemonExe)) { log.Warning("No daemon exe at {Exe:l}; the daemon is not started", installer.InstalledDaemonExe); return; }
            if (installer.EnsureDaemon(installer.InstalledDaemonExe) is { } did) log.Information("UiHost {Did:l}", did);
        }
        catch (Exception ex) { log.Warning(ex, "Ensuring the daemon failed; contained"); }
    });
    app.MapElectronHost();
    app.MapTermSocket();
    app.MapPeerChatSocket();
    // Running, for the daemon's crash check (M.ORCH-T4893): a clean exit takes the mark away; a crash leaves it, and the CLIs'
    // life rafts open until a UiHost runs again.
    MindAttic.SideBar.Sessions.UiHostAlive.Mark(Environment.ProcessId);
    await app.RunAsync();
    MindAttic.SideBar.Sessions.UiHostAlive.Clear(Environment.ProcessId);
    return 0;
}
catch (Exception ex)
{
    log.Fatal(ex, "UiHost failed to start or run");
    return 1;
}
finally
{
    OrchestratorLog.Stop();
}
