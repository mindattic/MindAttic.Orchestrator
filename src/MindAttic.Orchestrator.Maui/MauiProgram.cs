using Microsoft.Extensions.Logging;
using MindAttic.Components.Maui.WebShell;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Hosting;
using MindAttic.Orchestrator.Client.WebRelay;

namespace MindAttic.Orchestrator.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.UseMindAtticWebShell();
        var options = BackendOptions.FromEnvironment("maui");
        builder.Logging.AddProvider(new FileLogProvider(options.LogPath, options.LogMaxBytes));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<HostConnection>();
        builder.Services.AddSingleton<RelayHost>();
        var app = builder.Build();
        app.Services.GetRequiredService<HostConnection>().Start();
        return app;
    }
}
