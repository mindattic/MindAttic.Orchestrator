using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// The Flow summaries this machine holds (M.ORCH-T4704), two files in <paramref name="dir"/> as <see cref="CapacityBook"/> keeps
/// its readings: its own latest summary (<see cref="FlowPeers.Own"/>), which UiHost writes, and the latest summary each peer
/// answered over its link, which the Gateway's <see cref="FlowExchange"/> writes. Two marks say who watches the metrics
/// (M.ORCH-T4706): UiHost's while one of its own sessions is subscribed to them, which this node's pulls pass on to its peers, and
/// the Gateway's when a peer's pull said it watches, which tells UiHost to keep sampling for it.
/// </summary>
public sealed class FlowBook(string dir)
{
    public static FlowBook Default => new(NodeKeys.Dir);

    private static readonly Lock gate = new();
    private string SelfFile => Path.Combine(dir, "flow.json");
    private string PeersFile => Path.Combine(dir, "peer-flow.json");
    private string WatchFile => Path.Combine(dir, "flow-watch.json");
    private string AskedFile => Path.Combine(dir, "flow-asked.json");

    /// <summary>How long a mark counts: two pull intervals, so one missed pull doesn't drop it.</summary>
    public static readonly TimeSpan MarkWindow = TimeSpan.FromSeconds(FlowExchange.DefaultIntervalSeconds * 2);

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

    /// <summary>UiHost: one of this node's own sessions watches the metrics at <paramref name="nowUtc"/>.</summary>
    public void MarkWatching(DateTime nowUtc) => CapacityBook.Write(dir, WatchFile, new FlowMark(nowUtc));

    /// <summary>Whether this node's own sessions watched the metrics within <see cref="MarkWindow"/>.</summary>
    public bool Watching(DateTime nowUtc) => Recent(WatchFile, nowUtc);

    /// <summary>The Gateway: a peer's pull said it watches the metrics at <paramref name="nowUtc"/>.</summary>
    public void MarkAsked(DateTime nowUtc) => CapacityBook.Write(dir, AskedFile, new FlowMark(nowUtc));

    /// <summary>Whether a peer said it watches the metrics within <see cref="MarkWindow"/>.</summary>
    public bool Asked(DateTime nowUtc) => Recent(AskedFile, nowUtc);

    private static bool Recent(string file, DateTime nowUtc) =>
        CapacityBook.Read<FlowMark>(file) is { } mark && (nowUtc - mark.Utc).Duration() <= MarkWindow;

    private void Change(Func<IReadOnlyList<FlowPeer>, List<FlowPeer>> change)
    {
        lock (gate) CapacityBook.Write(dir, PeersFile, change(Peers()));
    }

    internal sealed record FlowMark(DateTime Utc);
}

/// <summary>
/// Pulls each linked peer's Flow summary over the link's rpc channel (M.ORCH-T4704, docs/electron/flow.md section 5): a
/// <see cref="PeerRpc.Flow"/> call on every link as it comes up and again every interval this node's own summary names, each
/// answer kept in the <see cref="FlowBook"/>; a link that goes down drops its peer's summary. Every node pulls on each of its
/// links, so both sides of a link learn the other's. A call refused because the link's one rpc channel is busy, or by a peer
/// without the method, is skipped quietly; the next interval tries again. The summary is ids and counts only. Each pull says whether
/// this node watches the peer's metrics (<see cref="FlowBook.Watching"/>, M.ORCH-T4706), so the peer samples them only while
/// someone does; under Tailscale <c>GET</c> <see cref="Route"/> with a peer's token carries the same answer.
/// </summary>
public sealed class FlowExchange(FlowBook book, Action<string>? log = null) : IDisposable
{
    /// <summary>How often a link is pulled before this node has a summary of its own to name the interval.</summary>
    public const int DefaultIntervalSeconds = 30;

    /// <summary>The Gateway's HTTP route for the same answer (M.ORCH-T4706); <c>?watch=1</c> says the caller watches.</summary>
    public const string Route = "/mesh/flow";

    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, DateTime> answered = new(StringComparer.Ordinal);

    /// <summary>Whether <paramref name="peerNodeId"/>'s link answered a pull with its summary within <see cref="FlowBook.MarkWindow"/>
    /// of <paramref name="nowUtc"/>: <see cref="FlowTailscalePull"/> (M.ORCH-T4714) pulls over Tailscale only when it didn't.</summary>
    public bool LinkAnswered(string peerNodeId, DateTime nowUtc) =>
        answered.TryGetValue(peerNodeId, out var at) && (nowUtc - at).Duration() <= FlowBook.MarkWindow;

    /// <summary><see cref="PeerRpc.Flow"/>'s answer: <paramref name="book"/>'s own summary as sent at <paramref name="nowUtc"/>, or
    /// null when it has none. <paramref name="watch"/>, the caller watches the metrics, is marked in the book first.</summary>
    public static JsonNode? Answer(FlowBook book, DateTime nowUtc, bool watch = false)
    {
        if (watch)
        {
            try { book.MarkAsked(nowUtc); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return book.Self() is { } summary ? JsonSerializer.SerializeToNode(summary.Sent(nowUtc), CapacityBook.Json) : null;
    }

    /// <summary>Whether a <see cref="PeerRpc.Flow"/> call's params say the caller watches the metrics.</summary>
    public static bool Watches(JsonNode? args) => args is JsonObject o && o["watch"] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>Calls <see cref="PeerRpc.Flow"/> on <paramref name="link"/>'s peer; its summary, kept, or null when it had none or
    /// answered one that isn't its own or of another version.</summary>
    public async Task<FlowSummary?> PullAsync(ChannelRegistry channels, IPeerLink link, CancellationToken cancel = default)
    {
        var result = await PeerRpc.CallAsync(channels, link, PeerRpc.Flow, new JsonObject { ["watch"] = book.Watching(DateTime.UtcNow) }, cancel);
        if (result?.Deserialize<FlowSummary>(CapacityBook.Json) is not { V: FlowSummary.Version } summary || summary.NodeId != link.PeerNodeId)
        {
            answered.TryRemove(link.PeerNodeId, out _);
            return null;
        }
        book.Keep(link.PeerNodeId, summary, DateTime.UtcNow);
        answered[link.PeerNodeId] = DateTime.UtcNow;
        return summary;
    }

    /// <summary>Pulls over every link <paramref name="manager"/> holds as it comes up and every interval after, and forgets a peer's
    /// summary when its link goes down.</summary>
    public void Attach(PeerConnectionManager manager)
    {
        manager.LinkUp += link => _ = TryPullAsync(manager.Channels, link);
        manager.LinkDown += (link, reason) =>
        {
            answered.TryRemove(link.PeerNodeId, out _);
            Try(() => book.Forget(link.PeerNodeId));
        };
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
        catch (ChannelRefusedException) { answered.TryRemove(link.PeerNodeId, out _); }
        catch (PeerRpcException e) when (e.Code == PeerRpc.MethodNotFound) { answered.TryRemove(link.PeerNodeId, out _); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            answered.TryRemove(link.PeerNodeId, out _);
            log?.Invoke($"flow summary from {Short(link.PeerNodeId)} failed: {e.Message}");
        }
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"flow book: {e.Message}"); }
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
