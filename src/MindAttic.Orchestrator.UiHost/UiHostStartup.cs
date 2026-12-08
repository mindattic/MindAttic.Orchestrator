using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.Ui.Dashboard;
using Serilog;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>UiHost's wiring on the kit host, kept out of Program so the startup test builds the same app.</summary>
public static class UiHostStartup
{
    /// <summary>
    /// Takes <see cref="UiHostOptions.MutexName"/>; null when another UiHost on this machine and Windows user already holds it.
    /// Dispose the mutex at exit.
    /// </summary>
    public static Mutex? TakeInstance()
    {
        var mutex = new Mutex(initiallyOwned: true, UiHostOptions.MutexName, out var created);
        if (created) return mutex;
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// The kit host as Orchestrator's: app name Orchestrator, path <c>/ui</c>, its <c>ILogger</c> output into OrchestratorLog
    /// (the static Serilog logger <see cref="OrchestratorLog.Start"/> set) instead of the kit's own log database, the idle exit,
    /// the generated <see cref="IOrchestratorMethods"/> contract run on the hosted <see cref="DashboardModel"/>, the
    /// <c>host.info</c> state path and the model's slices published through <see cref="SliceAdapter"/> (M.ORCH-T3646).
    /// Register more with <c>AddSingleton&lt;IUiSliceSource&gt;</c> before <c>Build</c>.
    /// </summary>
    public static WebApplicationBuilder Configure(WebApplicationBuilder builder, UiHostOptions options)
    {
        builder.AddElectronHost(host =>
        {
            host.AppName = UiHostOptions.AppName;
            host.Path = UiHostOptions.SocketPath;
            host.UseMindAtticLog = false;
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(dispose: false);
        builder.Services.AddSingleton(options);
        builder.Services.AddHostedService<IdleExitService>();
        builder.Services.AddHostedService<HostInfoService>();
        builder.Services.AddSingleton(_ => new DashboardModel(new ThreadPoolUiScheduler()));
        builder.Services.AddHostedService<DashboardModelService>();
        builder.Services.AddSingleton<IUiSliceSource>(services => services.GetRequiredService<DashboardModel>().Tabs);
        builder.Services.AddHostedService<SliceAdapter>();
        builder.AddContract<IOrchestratorMethods, OrchestratorMethods>();
        return builder;
    }
}
