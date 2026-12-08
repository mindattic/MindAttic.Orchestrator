using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Rendezvous;

/// <summary>Writes the registry to its snapshot file every 30 seconds and on stop (M.ORCH-T3697), so a restart keeps the
/// registrations that are still live.</summary>
internal sealed class RendezvousSnapshotService(RendezvousRegistry registry, string file) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try { while (await timer.WaitForNextTickAsync(stop)) registry.Save(file); }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken cancel)
    {
        await base.StopAsync(cancel);
        registry.Save(file);
    }
}
