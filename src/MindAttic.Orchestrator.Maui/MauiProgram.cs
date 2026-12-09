using Microsoft.Extensions.Logging;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        var options = BackendOptions.FromEnvironment("maui");
        builder.Logging.AddProvider(new FileLogProvider(options.LogPath, options.LogMaxBytes));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<HostConnection>();
        builder.Services.AddSingleton<IHostLink>(services => services.GetRequiredService<HostConnection>());
        builder.Services.AddOrchestratorClient(new OrchestratorClientOptions { UiPatchBatchMs = options.UiPatchBatchMs, RequestTimeoutMs = options.RequestTimeoutMs });
        var app = builder.Build();
        app.Services.GetRequiredService<OrchestratorClient>();
        app.Services.GetRequiredService<HostConnection>().Start();
        return app;
    }
}
