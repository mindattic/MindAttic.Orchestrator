using MindAttic.Components.Electron.Host;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Stops UiHost once it has had no client for <see cref="UiHostOptions.IdleExit"/>, counted from its start or its last client
/// leaving; the next Electron window starts it again (docs/electron/architecture.md section 2).
/// </summary>
internal sealed class IdleExitService(HostSessions sessions, IElectronHostLifetime lifetime, UiHostOptions options, ILogger<IdleExitService> logger)
    : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    /// <summary>Whether a host with no client since <paramref name="lastClient"/> should exit at <paramref name="now"/>.</summary>
    internal static bool Due(DateTime lastClient, DateTime now, TimeSpan idleExit) => now - lastClient >= idleExit;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastClient = DateTime.UtcNow;
        using var timer = new PeriodicTimer(CheckEvery);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = DateTime.UtcNow;
            if (sessions.All.Count > 0)
            {
                lastClient = now;
                continue;
            }
            if (!Due(lastClient, now, options.IdleExit)) continue;
            logger.LogInformation("No client for {Minutes} min; UiHost exits", options.IdleExit.TotalMinutes);
            lifetime.Shutdown("idle");
            return;
        }
    }
}
