using MindAttic.Orchestrator.Maui.Hosting;

namespace MindAttic.Orchestrator.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton(BackendOptions.FromEnvironment());
        builder.Services.AddSingleton<HostConnection>();
        var app = builder.Build();
        app.Services.GetRequiredService<HostConnection>().Start();
        return app;
    }
}
