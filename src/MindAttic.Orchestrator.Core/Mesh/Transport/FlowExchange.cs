using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// The Flow summaries this machine holds (M.ORCH-T4704), two files in <paramref name="dir"/> as <see cref="CapacityBook"/> keeps
/// its readings: its own latest summary (<see cref="FlowPeers.Own"/>), which UiHost writes, and the latest summary each peer
/// answered over its link, which the Gateway's <see cref="FlowExchange"/> writes.
/// </summary>
public sealed class FlowBook(string dir)
{
    public static FlowBook Default => new(NodeKeys.Dir);

    private static readonly Lock gate = new();
    private string SelfFile => Path.Combine(dir, "flow.json");
    private string PeersFile => Path.Combine(dir, "peer-flow.json");

    /// <summary>This node's own latest summary; null when UiHost hasn't written one.</summary>
    public FlowSummary? Self() => CapacityBook.Read<FlowSummary>(SelfFile);

    public void WriteSelf(FlowSummary summary) => CapacityBook.Write(dir, SelfFile, summary);

    /// <summary>Each peer's latest summary over a link.</summary>
    public IReadOnlyList<FlowPeer> Peers() => CapacityBook.Read<List<FlowPeer>>(PeersFile) ?? [];

    /// <summary>Keeps <paramref name="summary"/> as <paramref name="peerNodeId"/>'s latest.</summary>
    public void Keep(string peerNodeId, FlowSummary summary, DateTime receivedUtc) =>
        Change(peers => [.. peers.Where(p => p.NodeId != peerNodeId), new FlowPeer(peerNodeId, summary, receivedUtc)]);

    /// <summary>Drops <paramref name="peerNodeId"/>'s summary (its link went down).</summary>
    public void Forget(string peerNodeId) => Change(peers => [.. peers.Where(p => p.NodeId != peerNodeId)]);

    private void Change(Func<IReadOnlyList<FlowPeer>, List<FlowPeer>> change)
    {
        lock (gate) CapacityBook.Write(dir, PeersFile, change(Peers()));
    }
}

/// <summary>
/// Pulls each linked peer's Flow summary over the link's rpc channel (M.ORCH-T4704, docs/electron/flow.md section 5): a
/// <see cref="PeerRpc.Flow"/> call on every link as it comes up and again every interval this node's own summary names, each
/// answer kept in the <see cref="FlowBook"/>; a link that goes down drops its peer's summary. Every node pulls on each of its
/// links, so both sides of a link learn the other's. A call refused because the link's one rpc channel is busy, or by a peer
/// without the method, is skipped quietly; the next interval tries again. The summary is ids and counts only.
/// </summary>
public sealed class FlowExchange(FlowBook book, Action<string>? log = null) : IDisposable
{
    /// <summary>How often a link is pulled before this node has a summary of its own to name the interval.</summary>
    public const int DefaultIntervalSeconds = 30;

    private readonly CancellationTokenSource stop = new();

    /// <summary><see cref="PeerRpc.Flow"/>'s answer: <paramref name="book"/>'s own summary as sent at <paramref name="nowUtc"/>, or
    /// null when it has none.</summary>
    public static JsonNode? Answer(FlowBook book, DateTime nowUtc) =>
        book.Self() is { } summary ? JsonSerializer.SerializeToNode(summary.Sent(nowUtc), CapacityBook.Json) : null;

    /// <summary>Calls <see cref="PeerRpc.Flow"/> on <paramref name="link"/>'s peer; its summary, kept, or null when it had none or
    /// answered one that isn't its own or of another version.</summary>
    public async Task<FlowSummary?> PullAsync(ChannelRegistry channels, IPeerLink link, CancellationToken cancel = default)
    {
        var result = await PeerRpc.CallAsync(channels, link, PeerRpc.Flow, cancel: cancel);
        if (result?.Deserialize<FlowSummary>(CapacityBook.Json) is not { V: FlowSummary.Version } summary || summary.NodeId != link.PeerNodeId) return null;
        book.Keep(link.PeerNodeId, summary, DateTime.UtcNow);
        return summary;
    }

    /// <summary>Pulls over every link <paramref name="manager"/> holds as it comes up and every interval after, and forgets a peer's
    /// summary when its link goes down.</summary>
    public void Attach(PeerConnectionManager manager)
    {
        manager.LinkUp += link => _ = TryPullAsync(manager.Channels, link);
        manager.LinkDown += (link, _) => Try(() => book.Forget(link.PeerNodeId));
        _ = RefreshAsync(manager, stop.Token);
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }

    private async Task RefreshAsync(PeerConnectionManager manager, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            foreach (var link in manager.Links) _ = TryPullAsync(manager.Channels, link);
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, book.Self()?.IntervalSeconds ?? DefaultIntervalSeconds)), cancel); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task TryPullAsync(ChannelRegistry channels, IPeerLink link)
    {
        try { await PullAsync(channels, link, stop.Token); }
        catch (ChannelRefusedException) { }
        catch (PeerRpcException e) when (e.Code == PeerRpc.MethodNotFound) { }
        catch (Exception e) when (e is not OperationCanceledException) { log?.Invoke($"flow summary from {Short(link.PeerNodeId)} failed: {e.Message}"); }
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"flow book: {e.Message}"); }
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
