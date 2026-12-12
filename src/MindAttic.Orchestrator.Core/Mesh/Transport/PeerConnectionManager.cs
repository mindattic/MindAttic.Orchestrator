namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// Keeps one link per peer (M.ORCH-T3700, docs/electron/mesh-transport.md section 8). Every link, dialled or accepted, goes
/// through <see cref="Adopt"/>: a peer the roster refuses is closed, and when both sides dialled at once the link dialled by the
/// lower NodeId is kept and the other closed. <see cref="Keep"/> holds a peer's link up, redialling after a failure or a drop
/// with jittered exponential backoff between <see cref="PeerLinkOptions.RetryMin"/> and <see cref="PeerLinkOptions.RetryMax"/>.
/// Which candidates to dial and in what order is the caller's (NAT traversal, M.ORCH-T3701); what runs over a link is the
/// channel layer's (M.ORCH-T3702): every link kept is served by <see cref="Channels"/> from the moment it is adopted
/// (M.ORCH-T3795), so that registry is the only thing accepting a link's streams.
/// </summary>
public sealed class PeerConnectionManager(PeerLinkSecurity self, PeerLinkOptions options, Action<string>? log = null, ChannelRegistry? channels = null,
    Flow.MeshFlow? flow = null) : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, IPeerLink> links = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> kept = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> refusedTold = new(StringComparer.Ordinal);

    public PeerLinkSecurity Self => self;
    public PeerLinkOptions Options => options;

    /// <summary>The one registry serving every link this manager keeps: register a kind's handler on it, and open channels
    /// through it.</summary>
    public ChannelRegistry Channels { get; } = channels ?? new ChannelRegistry(ChannelOptions.Default with { Window = options.ChannelWindow }, flow);

    /// <summary>The Flow counters of this manager's links and channels (M.ORCH-T3931), when it counts.</summary>
    public Flow.MeshFlow? Flow => flow;

    /// <summary>A link came up, or replaced the peer's earlier one.</summary>
    public event Action<IPeerLink>? LinkUp;

    /// <summary>The peer's link went down, with the reason; <see cref="Keep"/> redials it.</summary>
    public event Action<IPeerLink, string>? LinkDown;

    /// <summary>The links up now.</summary>
    public IReadOnlyList<IPeerLink> Links
    {
        get { lock (gate) return links.Values.Where(l => l.IsOpen).ToList(); }
    }

    /// <summary>The peer's link when it is up.</summary>
    public IPeerLink? Link(string peerNodeId)
    {
        lock (gate) return links.TryGetValue(peerNodeId, out var link) && link.IsOpen ? link : null;
    }

    /// <summary>Takes a new link: returns the peer's link kept after the one-link-per-pair rule, closing the other.</summary>
    public IPeerLink Adopt(IPeerLink link)
    {
        var peer = link.PeerNodeId;
        if (flow is not null && link is PeerLink counted) counted.Flow = flow.LinkTo(peer);
        if (self.Refuses(peer))
        {
            _ = link.CloseAsync("the node is revoked");
            throw new System.Security.Authentication.AuthenticationException("the node is revoked");
        }
        if (link.Remote is { } remote && Candidates.Refused(remote.Address))
        {
            _ = link.CloseAsync("Tailscale is forbidden");
            if (refusedTold.TryAdd(peer, 0)) log?.Invoke($"mesh links: Tailscale is forbidden; closed {Short(peer)}'s link from a Tailscale address");
            throw new IOException("the link is over a Tailscale address and Tailscale is forbidden");
        }
        IPeerLink held;
        IPeerLink? loser = null;
        lock (gate)
        {
            if (!links.TryGetValue(peer, out var existing) || !existing.IsOpen) links[peer] = held = link;
            else if (Prefer(link, existing))
            {
                links[peer] = held = link;
                loser = existing;
            }
            else
            {
                held = existing;
                loser = link;
            }
        }
        if (loser is not null) _ = loser.CloseAsync("another link to the peer is kept");
        if (ReferenceEquals(held, link))
        {
            log?.Invoke($"mesh link up to {Short(peer)} via {link.Metrics.Path} ({link.Metrics.Carrier})");
            _ = WatchAsync(link);
            _ = Channels.ServeAsync(link);
            LinkUp?.Invoke(link);
        }
        return held;
    }

    /// <summary>Whether <paramref name="candidate"/> should replace <paramref name="existing"/>: a QUIC link replaces a WebSocket
    /// one (M.ORCH-T4839: a link that came up over the gateway fallback moves to QUIC once a path opens; both ends rank alike);
    /// between links on the same carrier, only when it was dialled by the lower NodeId of the pair and the existing one wasn't.</summary>
    internal bool Prefer(IPeerLink candidate, IPeerLink existing)
    {
        var carrier = Rank(candidate).CompareTo(Rank(existing));
        if (carrier != 0) return carrier > 0;
        var lower = string.CompareOrdinal(self.NodeId, candidate.PeerNodeId) < 0 ? self.NodeId : candidate.PeerNodeId;
        return candidate.DialledBy == lower && existing.DialledBy != lower;
    }

    /// <summary>Holds a link to <paramref name="peerNodeId"/> up with <paramref name="dial"/> (which tries its paths in order and
    /// returns the first that completes) until <see cref="ForgetAsync"/>.</summary>
    public void Keep(string peerNodeId, Func<CancellationToken, Task<IPeerLink>> dial)
    {
        var stop = new CancellationTokenSource();
        lock (gate)
        {
            if (kept.ContainsKey(peerNodeId)) { stop.Dispose(); return; }
            kept[peerNodeId] = stop;
        }
        _ = KeepAsync(peerNodeId, dial, stop.Token);
    }

    /// <summary>Stops holding the peer's link up and closes it.</summary>
    public async Task ForgetAsync(string peerNodeId, string reason = "forgotten")
    {
        CancellationTokenSource? stop;
        IPeerLink? link;
        lock (gate)
        {
            kept.Remove(peerNodeId, out stop);
            links.Remove(peerNodeId, out link);
        }
        stop?.Cancel();
        stop?.Dispose();
        if (link is not null) await link.CloseAsync(reason);
    }

    /// <summary>Closes every link whose peer the roster now refuses (after a newer roster arrives).</summary>
    public async Task CloseRefusedAsync()
    {
        foreach (var link in Links.Where(l => self.Refuses(l.PeerNodeId)))
            await link.CloseAsync("the node is revoked");
    }

    /// <summary>Answers a peer that dialled this node's <c>/mesh/link</c> over <paramref name="carrier"/>, keeping the link until it
    /// closes (the Gateway's request lives that long). <paramref name="authenticated"/> runs once the peer proved a mesh certificate.</summary>
    public async Task AcceptWssAsync(Stream carrier, CancellationToken cancel, Action? authenticated = null)
    {
        WssPeerLink link;
        try
        {
            link = await WssPeerLink.AcceptAsync(carrier, PeerPaths.Direct, self, options, cancel);
            authenticated?.Invoke();
            if (!ReferenceEquals(Adopt(link), link)) return;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log?.Invoke($"mesh link refused at /mesh/link: {e.Message}");
            await carrier.DisposeAsync();
            return;
        }
        await using (cancel.Register(() => _ = link.CloseAsync("the Gateway request ended")))
            await link.Closed;
    }

    /// <summary>Takes every peer that dials <paramref name="listener"/> until <paramref name="cancel"/>.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux"), System.Runtime.Versioning.SupportedOSPlatform("macos"), System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ServeQuicAsync(QuicPeerListener listener, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try { Adopt(await listener.AcceptAsync(PeerPaths.Direct, cancel)); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception e) { log?.Invoke($"mesh QUIC link refused: {e.Message}"); }
        }
    }

    /// <summary>The wait before redial number <paramref name="attempt"/> (0 first): the minimum doubled per attempt up to the
    /// maximum, then jittered by <paramref name="unit"/> (0 to 1) between half and all of it, never under the minimum.</summary>
    public static TimeSpan Backoff(int attempt, TimeSpan min, TimeSpan max, double unit)
    {
        var ceiling = Math.Min(max.TotalMilliseconds, min.TotalMilliseconds * Math.Pow(2, Math.Clamp(attempt, 0, 30)));
        return TimeSpan.FromMilliseconds(Math.Max(min.TotalMilliseconds, ceiling * (0.5 + Math.Clamp(unit, 0, 1) / 2)));
    }

    private async Task KeepAsync(string peer, Func<CancellationToken, Task<IPeerLink>> dial, CancellationToken stop)
    {
        var attempt = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var link = Link(peer) ?? Adopt(await dial(stop));
                var up = DateTimeOffset.UtcNow;
                await link.Closed.WaitAsync(stop);
                if (DateTimeOffset.UtcNow - up >= options.RetryMax) attempt = 0;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log?.Invoke($"mesh link to {Short(peer)} failed: {e.Message}"); }
            try { await Task.Delay(Backoff(attempt++, options.RetryMin, options.RetryMax, Random.Shared.NextDouble()), stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task WatchAsync(IPeerLink link)
    {
        var reason = await link.Closed;
        bool current;
        lock (gate)
        {
            current = links.TryGetValue(link.PeerNodeId, out var held) && ReferenceEquals(held, link);
            if (current) links.Remove(link.PeerNodeId);
        }
        if (!current) return;
        log?.Invoke($"mesh link down to {Short(link.PeerNodeId)}: {reason}");
        LinkDown?.Invoke(link, reason);
    }

    private static int Rank(IPeerLink link) => link.Metrics.Carrier == "quic" ? 1 : 0;

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;

    public async ValueTask DisposeAsync()
    {
        List<CancellationTokenSource> stops;
        List<IPeerLink> open;
        lock (gate)
        {
            stops = [.. kept.Values];
            open = [.. links.Values];
            kept.Clear();
        }
        foreach (var stop in stops) { stop.Cancel(); stop.Dispose(); }
        foreach (var link in open) await link.CloseAsync("shutting down");
    }
}
