using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>Path selection's numbers, each a bounded setting (docs/electron/mesh-transport.md section 13).</summary>
public sealed record PathOptions(TimeSpan PunchTimeout, TimeSpan DirectRetry, TimeSpan Probe, int PunchPort, int MaxCandidates)
{
    public static PathOptions From(OrchestratorSettings s) => new(
        TimeSpan.FromSeconds(s.MeshPunchTimeoutSeconds),
        TimeSpan.FromSeconds(s.MeshDirectRetrySeconds),
        TimeSpan.FromMilliseconds(s.MeshPunchProbeMs),
        s.MeshPunchPort,
        RendezvousRegistry.MaxCandidates);

    public static PathOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>No path to the peer came up; the message names each path's failure.</summary>
public sealed class PeerUnreachableException(string message) : Exception(message);

/// <summary>
/// Picks the path a peer link takes (M.ORCH-T3701, docs/electron/mesh-transport.md section 8). Every direct candidate (LAN,
/// direct public, punched, overlay) is dialled at once and the first to complete is kept, ties going by path order; the others
/// are cancelled, or closed if they complete anyway. When none is up within <see cref="PathOptions.PunchTimeout"/> the relay
/// candidates are dialled in order. A link on the relay keeps trying the direct candidates every
/// <see cref="PathOptions.DirectRetry"/> and moves off the relay when one comes up. The path taken is the link's
/// <see cref="PeerLinkMetrics.Path"/>.
/// </summary>
public sealed class PathSelector(PathOptions options, Action<string>? log = null)
{
    public PathOptions Options => options;

    /// <summary>Brings up a link over the best path of <paramref name="candidates"/> (from <see cref="Candidates.Order"/>), dialling
    /// each with <paramref name="dial"/>.</summary>
    public async Task<IPeerLink> SelectAsync(IReadOnlyList<PeerCandidate> candidates, Func<PeerCandidate, CancellationToken, Task<IPeerLink>> dial, CancellationToken cancel = default)
    {
        var failures = new List<string>();
        if (await RaceAsync(candidates.Where(c => Candidates.IsDirect(c.Path)).ToList(), dial, failures, cancel) is { } direct) return direct;
        foreach (var relay in candidates.Where(c => !Candidates.IsDirect(c.Path)))
        {
            try { return await dial(relay, cancel); }
            catch (Exception e) when (!cancel.IsCancellationRequested) { failures.Add($"{relay.Path}: {e.Message}"); }
        }
        throw new PeerUnreachableException(failures.Count == 0 ? "the peer has no candidates" : string.Join("; ", failures));
    }

    /// <summary>The dial function for <see cref="PeerConnectionManager.Keep"/>: selects a path over fresh
    /// <paramref name="candidates"/>, and when it lands on the relay keeps trying direct ones, handing a direct link that comes up to
    /// <paramref name="adopt"/> after closing the relayed one.</summary>
    public Func<CancellationToken, Task<IPeerLink>> Dialer(Func<CancellationToken, Task<IReadOnlyList<PeerCandidate>>> candidates,
        Func<PeerCandidate, CancellationToken, Task<IPeerLink>> dial, Action<IPeerLink> adopt) => async cancel =>
    {
        var link = await SelectAsync(await candidates(cancel), dial, cancel);
        if (!Candidates.IsDirect(link.Metrics.Path)) _ = UpgradeAsync(link, candidates, dial, adopt, cancel);
        return link;
    };

    /// <summary>Answers the rendezvous's <paramref name="signal"/> from the side that didn't ask for it: unless
    /// <paramref name="current"/> is already a direct link, selects a path over the signal's candidates (direct ones only while a
    /// relayed link is up) and hands it to <paramref name="adopt"/>, closing the relayed link it replaces.</summary>
    public async Task AnswerAsync(PunchSignal signal, LanPeerHint? lan, IPeerLink? current, Func<PeerCandidate, CancellationToken, Task<IPeerLink>> dial,
        Action<IPeerLink> adopt, CancellationToken cancel = default)
    {
        var relayed = current is { IsOpen: true } ? current : null;
        if (relayed is not null && Candidates.IsDirect(relayed.Metrics.Path)) return;
        var candidates = Candidates.Order(lan, signal, null, options.MaxCandidates);
        IPeerLink? link;
        if (relayed is null) link = await SelectAsync(candidates, dial, cancel);
        else link = await RaceAsync(candidates.Where(c => Candidates.IsDirect(c.Path)).ToList(), dial, [], cancel);
        if (link is null) return;
        if (relayed is not null) await relayed.CloseAsync("a direct path came up");
        adopt(link);
    }

    /// <summary>The dial function for one candidate toward <paramref name="peerNodeId"/>: QUIC to the address of a LAN, direct or
    /// overlay candidate, a punch through <paramref name="punch"/> for a punched one, and the WebSocket relay of the rendezvous at
    /// <paramref name="rendezvous"/> (its session from the punch signal) for a relayed one.</summary>
    public Func<PeerCandidate, CancellationToken, Task<IPeerLink>> Dial(string peerNodeId, PeerLinkSecurity self, PeerLinkOptions link, PunchPort? punch, Uri? rendezvous) =>
        async (candidate, cancel) => candidate switch
        {
            { Path: PeerPaths.Punched, Signal: { } signal } when punch is not null =>
                await punch.LinkAsync(signal, self, link, options.Probe, options.PunchTimeout, cancel),
            { Path: PeerPaths.RelayWs, Signal: { } signal } when rendezvous is not null =>
                await RelayAsync(rendezvous, signal.SessionId, peerNodeId, self, link, cancel),
            { EndPoint: { } at } when Candidates.IsDirect(candidate.Path) && QuicPlatform.Available =>
                await QuicPeerLink.DialAsync(at, peerNodeId, candidate.Path, self, link, cancel),
            _ => throw new NotSupportedException($"no way to dial a {candidate.Path} candidate here"),
        };

    private static async Task<IPeerLink> RelayAsync(Uri rendezvous, string session, string peer, PeerLinkSecurity self, PeerLinkOptions link, CancellationToken cancel)
    {
        var stream = await RelayClient.ConnectAsync(rendezvous, session, peer, self.Certificate, self.Validator, cancel);
        return await WssPeerLink.OverAsync(stream, RelayClient.IsTlsClient(self.NodeId, peer), peer, PeerPaths.RelayWs, self, link, cancel);
    }

    internal async Task UpgradeAsync(IPeerLink relayed, Func<CancellationToken, Task<IReadOnlyList<PeerCandidate>>> candidates,
        Func<PeerCandidate, CancellationToken, Task<IPeerLink>> dial, Action<IPeerLink> adopt, CancellationToken cancel)
    {
        while (relayed.IsOpen && !cancel.IsCancellationRequested)
        {
            try { await Task.WhenAny(Task.Delay(options.DirectRetry, cancel), relayed.Closed); }
            catch (OperationCanceledException) { return; }
            if (!relayed.IsOpen || cancel.IsCancellationRequested) return;
            try
            {
                var direct = (await candidates(cancel)).Where(c => Candidates.IsDirect(c.Path)).ToList();
                if (await RaceAsync(direct, dial, [], cancel) is not { } link) continue;
                await relayed.CloseAsync("a direct path came up");
                adopt(link);
                log?.Invoke($"mesh link to {Short(link.PeerNodeId)} moved off the relay to {link.Metrics.Path}");
                return;
            }
            catch (Exception e) when (!cancel.IsCancellationRequested) { log?.Invoke($"mesh direct retry to {Short(relayed.PeerNodeId)} failed: {e.Message}"); }
        }
    }

    /// <summary>Dials every candidate at once and keeps the first link to complete within the punch timeout (ties by candidate
    /// order), closing any other that completes; null when none does, each failure added to <paramref name="failures"/>.</summary>
    private async Task<IPeerLink?> RaceAsync(IReadOnlyList<PeerCandidate> candidates, Func<PeerCandidate, CancellationToken, Task<IPeerLink>> dial,
        List<string> failures, CancellationToken cancel)
    {
        if (candidates.Count == 0) return null;
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        window.CancelAfter(options.PunchTimeout);
        var pending = candidates.Select(c => (Candidate: c, Task: Attempt(c, dial, window.Token))).ToList();
        var expired = Task.Delay(Timeout.Infinite, window.Token);
        IPeerLink? won = null;
        while (pending.Count > 0 && won is null)
        {
            if (await Task.WhenAny(pending.Select(p => p.Task).Append(expired)) == expired) break;
            foreach (var done in pending.Where(p => p.Task.IsCompleted).ToList())
            {
                pending.Remove(done);
                if (done.Task.IsCompletedSuccessfully && won is null) won = done.Task.Result;
                else if (done.Task.IsCompletedSuccessfully) _ = done.Task.Result.CloseAsync("another path was kept");
                else failures.Add($"{done.Candidate.Path}: {done.Task.Exception?.GetBaseException().Message ?? "cancelled"}");
            }
        }
        window.Cancel();
        foreach (var late in pending)
        {
            failures.Add($"{late.Candidate.Path}: no answer within {options.PunchTimeout.TotalSeconds:0} s");
            _ = CloseIfUpAsync(late.Task);
        }
        if (won is not null)
        {
            log?.Invoke($"mesh path to {Short(won.PeerNodeId)}: {won.Metrics.Path}");
            return won;
        }
        cancel.ThrowIfCancellationRequested();
        return null;
    }

    private static async Task<IPeerLink> Attempt(PeerCandidate candidate, Func<PeerCandidate, CancellationToken, Task<IPeerLink>> dial, CancellationToken cancel) =>
        await dial(candidate, cancel);

    private static async Task CloseIfUpAsync(Task<IPeerLink> attempt)
    {
        try { await (await attempt).CloseAsync("another path was kept"); }
        catch { }
    }

    private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;
}
