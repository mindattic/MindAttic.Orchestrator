using MindAttic.Components.Electron.Host;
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
    /// (the static Serilog logger <see cref="OrchestratorLog.Start"/> set) instead of the kit's own log database, and the idle exit.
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
        return builder;
    }
}
