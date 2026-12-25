using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MindAttic.Components.Electron.Host;
using MindAttic.SideBar.Engine;
using MindAttic.SideBar.Engine.Contract;
using Serilog;

namespace MindAttic.SideBar.Engine;

/// <summary>
/// The Engine API host (M.ORCH-T5042): the kit's loopback host inside the daemon, at <see cref="EngineEndpoint.SocketPath"/>, its
/// discovery files under <see cref="EngineEndpoint.Folder"/> and authenticated by their per-start token as UiHost's /ui is, running
/// the generated <see cref="IEngineMethods"/> on <see cref="EngineMethods"/>. One per Windows user (the kit's single instance),
/// never idle-exiting; its log goes into OrchestratorLog. Started once the daemon holds its mutex, stopped as it exits.
/// </summary>
internal static class EngineApi
{
    public static WebApplication Build()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.AddElectronHost(host =>
        {
            host.AppName = EngineEndpoint.AppName;
            host.Path = EngineEndpoint.SocketPath;
            host.SingleInstance = true;
            host.UseMindAtticLog = false;
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(dispose: false);
        builder.Services.AddSingleton(_ => new MindAttic.SideBar.Settings.JsonStore());
        builder.Services.AddSingleton(services =>
        {
            var store = services.GetRequiredService<MindAttic.SideBar.Settings.JsonStore>();
            return new EngineCliOwner(store, new MindAttic.SideBar.Sessions.SessionControl(MindAttic.SideBar.OrchestratorOptions.Load(store)));
        });
        builder.Services.AddSingleton<EngineSignIns>();
        builder.AddContract<IEngineMethods, EngineMethods>();
        var app = builder.Build();
        app.MapElectronHost();
        return app;
    }

    /// <summary>Builds and starts the host; null, logged, when it can't (the daemon runs on without it).</summary>
    public static async Task<WebApplication?> StartAsync(Serilog.ILogger log)
    {
        try
        {
            var app = Build();
            if (!app.Services.GetRequiredService<IElectronHostInfo>().IsPrimary)
            {
                log.Warning("Another process serves the Engine API for this user; this daemon serves none");
                await app.DisposeAsync().ConfigureAwait(false);
                return null;
            }
            await app.StartAsync().ConfigureAwait(false);
            var info = app.Services.GetRequiredService<IElectronHostInfo>();
            log.Information("Engine API on 127.0.0.1:{Port}{Path:l}", info.Port, info.Path);
            return app;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error(ex, "The Engine API failed to start; the daemon runs on without it");
            return null;
        }
    }
}
