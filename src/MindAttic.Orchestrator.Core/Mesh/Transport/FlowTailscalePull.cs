using System.Collections.Concurrent;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// Pulls the Flow summary of each roster peer the links don't bring over Tailscale (M.ORCH-T4714): <c>GET</c>
/// <see cref="FlowExchange.Route"/> through the peer's gateway remote (<see cref="GatewayClient.FlowAsync"/>), every interval this
/// node's own summary names, each answer kept in the <see cref="FlowBook"/> when it names the roster member the remote's machine
/// is. A peer is pulled when <c>mesh.transport</c> includes Tailscale and, as <see cref="PeerRpc.OverAsync{T}"/> orders it, the
/// setting leaves its link out, it has no link, or its link didn't answer the last pull (<see cref="FlowExchange.LinkAnswered"/>).
/// One pull per peer per interval, all of a round's at once and the next round only after they end; a peer that stops answering
/// is forgotten, quietly. A summary its link brought is never forgotten here.
/// </summary>
public sealed class FlowTailscalePull(FlowBook book, FlowExchange links, Func<OrchestratorSettings?> settings, Func<RosterBody?> roster,
    Func<string, bool> linked, Func<GatewayRemote, bool, TimeSpan, CancellationToken, Task<(FlowSummary? Summary, string? Error)>>? fetch = null,
    Action<string>? log = null) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, byte> held = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GatewayClient> clients = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pulls every interval until disposed.</summary>
    public void Start() => _ = RunAsync(stop.Token);

    /// <summary>The peers to pull over Tailscale at <paramref name="nowUtc"/>, by NodeId; empty when the settings can't be read.</summary>
    public IReadOnlyDictionary<string, GatewayRemote> Wanted(DateTime nowUtc)
    {
        var wanted = new Dictionary<string, GatewayRemote>(StringComparer.Ordinal);
        if (settings() is not { } s || roster() is not { } body) return wanted;
        var kinds = MeshTransportChoice.Kinds(s.Gateway.MeshTransport);
        if (!kinds.Contains(MeshOverlayKind.Tailscale)) return wanted;
        var overLink = kinds.Contains(MeshOverlayKind.MindAtticTransport);
        var here = MeshConfig.Load()?.Machine ?? Environment.MachineName;
        foreach (var remote in s.Gateway.Remotes)
        {
            if (!GatewayRemotes.IsMeshPeer(remote) || GatewayRemotes.IsLinkOnly(remote) || !GatewayRemotes.IsValidName(remote.Name)) continue;
            if (string.Equals(remote.Name, here, StringComparison.OrdinalIgnoreCase)) continue;
            if (body.Find(remote.Name, new DateTimeOffset(nowUtc, TimeSpan.Zero)).Where(m => m.Has(RosterMember.Node)).ToList() is not [var member]) continue;
            if (overLink && linked(member.NodeId) && links.LinkAnswered(member.NodeId, nowUtc)) continue;
            wanted.TryAdd(member.NodeId, remote);
        }
        return wanted;
    }

    /// <summary>One round: pulls each of <see cref="Wanted"/> at once and waits for them all, and forgets what this pull kept for a
    /// peer no longer wanted that its link isn't answering for either.</summary>
    public async Task PullOnceAsync(DateTime nowUtc, CancellationToken cancel = default)
    {
        if (settings() is null) return;
        var wanted = Wanted(nowUtc);
        foreach (var gone in held.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
        {
            held.TryRemove(gone, out _);
            if (!links.LinkAnswered(gone, nowUtc)) Try(() => book.Forget(gone));
        }
        var timeout = Interval();
        var watching = book.Watching(nowUtc);
        await Task.WhenAll(wanted.Select(p => PullAsync(p.Key, p.Value, watching, timeout, cancel))).ConfigureAwait(false);
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
        foreach (var client in clients.Values) client.Dispose();
        clients.Clear();
    }

    private async Task PullAsync(string nodeId, GatewayRemote remote, bool watching, TimeSpan timeout, CancellationToken cancel)
    {
        FlowSummary? summary;
        try { (summary, _) = await (fetch ?? FetchAsync)(remote, watching, timeout, cancel).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
        catch (Exception e) when (e is not OutOfMemoryException) { summary = null; log?.Invoke($"flow summary from {remote.Name} over Tailscale failed: {e.Message}"); }
        if (summary is { V: FlowSummary.Version } answer && answer.NodeId == nodeId)
        {
            Try(() => book.Keep(nodeId, answer, DateTime.UtcNow));
            held[nodeId] = 0;
        }
        else if (held.TryRemove(nodeId, out _) && !links.LinkAnswered(nodeId, DateTime.UtcNow)) Try(() => book.Forget(nodeId));
    }

    private Task<(FlowSummary? Summary, string? Error)> FetchAsync(GatewayRemote remote, bool watching, TimeSpan timeout, CancellationToken cancel) =>
        Client(remote).FlowAsync(watching, timeout, cancel);

    /// <summary>The client <paramref name="remote"/>'s pulls go through, kept while the remote stays the same, so each rides its open
    /// TLS connection and minted token.</summary>
    private GatewayClient Client(GatewayRemote remote)
    {
        while (true)
        {
            if (clients.TryGetValue(remote.Name, out var kept))
            {
                if (kept.Remote == remote) return kept;
                if (!clients.TryRemove(new(remote.Name, kept))) continue;
                kept.Dispose();
            }
            var client = new GatewayClient(remote);
            if (clients.TryAdd(remote.Name, client)) return client;
            client.Dispose();
        }
    }

    private TimeSpan Interval() => TimeSpan.FromSeconds(Math.Max(1, book.Self()?.IntervalSeconds ?? FlowExchange.DefaultIntervalSeconds));

    private async Task RunAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try { await PullOnceAsync(DateTime.UtcNow, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception e) when (e is not OutOfMemoryException) { log?.Invoke($"flow summaries over Tailscale: {e.Message}"); }
            try { await Task.Delay(Interval(), cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke($"flow book: {e.Message}"); }
    }
}
