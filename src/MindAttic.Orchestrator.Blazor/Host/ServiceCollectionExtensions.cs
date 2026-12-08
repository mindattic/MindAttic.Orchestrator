using Microsoft.Extensions.DependencyInjection;

namespace MindAttic.Orchestrator.Blazor.Host;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the pages' <see cref="OrchestratorClient"/> and its <see cref="SliceStore"/> as singletons (M.ORCH-T4204).
    /// The app registers the <see cref="IHostLink"/> they connect through.
    /// </summary>
    public static IServiceCollection AddOrchestratorClient(this IServiceCollection services, OrchestratorClientOptions? options = null)
    {
        services.AddSingleton(options ?? new OrchestratorClientOptions());
        services.AddSingleton<SliceStore>();
        services.AddSingleton<OrchestratorClient>();
        return services;
    }
}
