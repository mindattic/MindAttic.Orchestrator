using System.Text.Json;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Writes this node's Flow summary (<see cref="FlowPeers.Own"/>) to the <see cref="FlowBook"/> the Gateway answers its peers from
/// (M.ORCH-T4705, docs/electron/flow.md section 5): after each topology change and metrics sample, at most once each, and only
/// when the summary differs from the last one written; and once every <see cref="FlowExchange.DefaultIntervalSeconds"/> regardless,
/// so an idle node's summary never ages into stale at its peers. Its metrics are the last sample's while samples are being taken and
/// a peer has lately said it watches them (<see cref="FlowPeerWatch"/>, M.ORCH-T4706), none otherwise.
/// </summary>
internal sealed class FlowSummaryWriter(FlowTopologyModel topology, FlowMetricsModel metrics, Flow.FlowRegistry registry, string nodeId,
    FlowBook book, FlowPeerWatch watch) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(FlowExchange.DefaultIntervalSeconds);
    private readonly Lock gate = new();
    private DateTime sampledUtc = DateTime.MinValue, writtenUtc = DateTime.MinValue;
    private string? written;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        topology.Changed += Write;
        metrics.Changed += Sampled;
        try
        {
            Write();
            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken)) Write();
        }
        catch (OperationCanceledException) { }
        finally
        {
            topology.Changed -= Write;
            metrics.Changed -= Sampled;
        }
    }

    private void Sampled()
    {
        lock (gate) sampledUtc = DateTime.UtcNow;
        Write();
    }

    private void Write()
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            var sampling = now - sampledUtc <= registry.Options.RateWindow * 2 && watch.Asked;
            var summary = FlowPeers.Own(nodeId, topology.Local, sampling ? metrics.Local : null, FlowExchange.DefaultIntervalSeconds, now);
            var content = JsonSerializer.Serialize(summary with { MeasuredUtc = default });
            if (content == written && now - writtenUtc < Interval) return;
            try { book.WriteSelf(summary); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            written = content;
            writtenUtc = now;
        }
    }
}
