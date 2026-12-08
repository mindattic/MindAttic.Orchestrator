using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Rendezvous.Relay;

/// <summary>Writes each relaying node's counters (bytes, sessions, drops) to the service's log every
/// <paramref name="interval"/> (M.ORCH-T3698), and only when they changed.</summary>
internal sealed class RelayMetricsService(RelayHub hub, TimeSpan interval, ILogger<RelayMetricsService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var last = new Dictionary<(string, string), RelayNodeMetrics>();
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
                foreach (var m in hub.Metrics())
                {
                    if (last.TryGetValue((m.MeshId, m.NodeId), out var before) && before == m) continue;
                    last[(m.MeshId, m.NodeId)] = m;
                    log.LogInformation("relay metrics {NodeId}: in {BytesIn} B, out {BytesOut} B, sessions {Sessions}, active {Active}, drops {Drops}",
                        m.NodeId, m.BytesIn, m.BytesOut, m.Sessions, m.Active, m.Drops);
                }
        }
        catch (OperationCanceledException) { }
    }
}
