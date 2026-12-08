using System.Collections.Concurrent;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>The relay's bounds (docs/electron/mesh-transport.md section 6), each a rendezvous command-line value:
/// <see cref="MbpsPerNode"/> (MeshRelayMbpsPerNode, 20) and <see cref="GbPerDay"/> (MeshRelayGbPerDay, 50) per node,
/// <see cref="SessionsPerNode"/> live or waiting sessions per node, and <see cref="PairTimeout"/>, how long the first side of a
/// session waits for the second.</summary>
public sealed record RelayLimits(int MbpsPerNode, int GbPerDay, int SessionsPerNode, TimeSpan PairTimeout)
{
    public static readonly RelayLimits Default = new(20, 50, 8, TimeSpan.FromSeconds(15));
}

/// <summary>Whether a relayed chunk may go now: <see cref="Allowed"/> false when the node's daily allowance is spent, otherwise
/// <see cref="Wait"/> is how long to hold it to keep the node under its rate.</summary>
public readonly record struct RelayCharge(bool Allowed, TimeSpan Wait);

/// <summary>
/// One node's relay allowance (M.ORCH-T3698): a token bucket of one second at <c>mbps</c> shared by all its sessions, and a daily
/// byte allowance that starts again each UTC day. Bytes are charged to the node that sent them, so one node can't spend another's.
/// </summary>
public sealed class RelayQuota(int mbps, int gbPerDay, TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly double bytesPerSecond = mbps * 1_000_000d / 8;
    private readonly long dailyBytes = gbPerDay * 1_000_000_000L;
    private readonly Lock gate = new();
    private double tokens = mbps * 1_000_000d / 8;
    private DateTimeOffset refilledAt = (clock ?? TimeProvider.System).GetUtcNow();
    private DateOnly day = DateOnly.FromDateTime((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
    private long usedToday;

    /// <summary>Bytes charged so far this UTC day.</summary>
    public long UsedToday { get { lock (gate) { Roll(clock.GetUtcNow()); return usedToday; } } }

    /// <summary>Charges <paramref name="bytes"/> sent by the node; see <see cref="RelayCharge"/>.</summary>
    public RelayCharge Charge(int bytes)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            Roll(now);
            if (usedToday + bytes > dailyBytes) return new RelayCharge(false, TimeSpan.Zero);
            usedToday += bytes;
            tokens = Math.Min(bytesPerSecond, tokens + (now - refilledAt).TotalSeconds * bytesPerSecond);
            refilledAt = now;
            tokens -= bytes;
            return new RelayCharge(true, tokens >= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(-tokens / bytesPerSecond));
        }
    }

    private void Roll(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (today == day) return;
        day = today;
        usedToday = 0;
    }
}

/// <summary>A node's relay counters: bytes it sent and was sent through the relay, sessions paired and live, and sessions dropped
/// (refused, unpaired in time, or cut at the daily allowance).</summary>
public sealed record RelayNodeMetrics(string MeshId, string NodeId, long BytesIn, long BytesOut, long Sessions, int Active, long Drops);

/// <summary>How a relay session ended.</summary>
public enum RelayOutcome { Closed, Refused, Busy, Unpaired, OverQuota }

/// <summary>
/// The relay (M.ORCH-T3698, docs/electron/mesh-transport.md section 6). Two nodes that can't reach each other directly each open a
/// stream to the rendezvous naming the same session id and each other's NodeId; the hub pairs them within one mesh and copies
/// bytes both ways until either side ends. What flows is the nodes' own end-to-end mutual TLS, so the hub only ever holds
/// ciphertext; it never parses, keeps or logs what it carries. Callers are already authenticated (their certificates passed
/// <see cref="RendezvousGate"/>), and pass the mesh id and NodeId those certificates name.
/// </summary>
public sealed class RelayHub(RelayLimits limits, TimeProvider? clock = null)
{
    /// <summary>The copy buffer: the most bytes charged or written at once.</summary>
    public const int ChunkSize = 16 * 1024;

    private sealed class Node(RelayQuota quota)
    {
        public readonly RelayQuota Quota = quota;
        public long BytesIn, BytesOut, Sessions, Drops;
        public int Active;
        public CancellationTokenSource Cut = new();
    }

    private sealed record Waiting(string NodeId, string PeerNodeId, Stream Stream, CancellationToken Cancel, TaskCompletionSource<RelayOutcome> Done);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(string Mesh, string Node), Node> nodes = new();
    private readonly ConcurrentDictionary<(string Mesh, string Session), Waiting> waiting = new();

    /// <summary>True for a session id the hub accepts: 8 to 64 letters, digits or dashes.</summary>
    public static bool IsSessionId(string? id) =>
        id is { Length: >= 8 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>Joins <paramref name="nodeId"/> to session <paramref name="sessionId"/> toward <paramref name="peerNodeId"/>, relaying
    /// <paramref name="stream"/> once the peer joins with the mirror-image request; completes when the session ends.</summary>
    public async Task<RelayOutcome> JoinAsync(string meshId, string nodeId, string peerNodeId, string sessionId, Stream stream, CancellationToken cancel = default)
    {
        var me = NodeOf(meshId, nodeId);
        using var cut = CancellationTokenSource.CreateLinkedTokenSource(cancel, Volatile.Read(ref me.Cut).Token);
        cancel = cut.Token;
        if (!IsSessionId(sessionId) || nodeId == peerNodeId) { Interlocked.Increment(ref me.Drops); return RelayOutcome.Refused; }
        if (Interlocked.Increment(ref me.Active) > limits.SessionsPerNode)
        {
            Interlocked.Decrement(ref me.Active);
            Interlocked.Increment(ref me.Drops);
            return RelayOutcome.Busy;
        }
        try
        {
            var key = (meshId, sessionId);
            var mine = new Waiting(nodeId, peerNodeId, stream, cancel, new TaskCompletionSource<RelayOutcome>(TaskCreationOptions.RunContinuationsAsynchronously));
            while (true)
            {
                if (waiting.TryAdd(key, mine)) return await AwaitPeer(key, mine, me);
                if (!waiting.TryRemove(key, out var first)) continue;
                if (first.NodeId != peerNodeId || first.PeerNodeId != nodeId)
                {
                    // Not the mirror image: neither side gets a relay, so a third node can't step into someone else's session.
                    first.Done.TrySetResult(RelayOutcome.Refused);
                    Interlocked.Increment(ref me.Drops);
                    return RelayOutcome.Refused;
                }
                var them = NodeOf(meshId, peerNodeId);
                Interlocked.Increment(ref me.Sessions);
                Interlocked.Increment(ref them.Sessions);
                using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, first.Cancel);
                var outcome = await Splice(stream, me, first.Stream, them, both);
                first.Done.TrySetResult(outcome);
                return outcome;
            }
        }
        finally { Interlocked.Decrement(ref me.Active); }
    }

    private async Task<RelayOutcome> AwaitPeer((string, string) key, Waiting mine, Node me)
    {
        try
        {
            return await mine.Done.Task.WaitAsync(limits.PairTimeout, clock, mine.Cancel);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            if (!waiting.TryRemove(new KeyValuePair<(string, string), Waiting>(key, mine)))
                return await mine.Done.Task; // the peer took it just now and is relaying; wait for that to end
            Interlocked.Increment(ref me.Drops);
            return RelayOutcome.Unpaired;
        }
    }

    private async Task<RelayOutcome> Splice(Stream a, Node nodeA, Stream b, Node nodeB, CancellationTokenSource both)
    {
        var ab = Pump(a, nodeA, b, nodeB, both.Token);
        var ba = Pump(b, nodeB, a, nodeA, both.Token);
        await Task.WhenAny(ab, ba);
        await both.CancelAsync();
        var outcomes = new List<RelayOutcome>();
        foreach (var pump in new[] { ab, ba })
        {
            try { outcomes.Add(await pump); }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { outcomes.Add(RelayOutcome.Closed); }
            catch (System.Net.WebSockets.WebSocketException) { outcomes.Add(RelayOutcome.Closed); }
        }
        return outcomes.Contains(RelayOutcome.OverQuota) ? RelayOutcome.OverQuota : RelayOutcome.Closed;
    }

    private async Task<RelayOutcome> Pump(Stream from, Node sender, Stream to, Node receiver, CancellationToken cancel)
    {
        var buffer = new byte[ChunkSize];
        while (true)
        {
            var read = await from.ReadAsync(buffer, cancel);
            if (read == 0) return RelayOutcome.Closed;
            var charge = sender.Quota.Charge(read);
            if (!charge.Allowed) { Interlocked.Increment(ref sender.Drops); return RelayOutcome.OverQuota; }
            if (charge.Wait > TimeSpan.Zero) await Task.Delay(charge.Wait, clock, cancel);
            await to.WriteAsync(buffer.AsMemory(0, read), cancel);
            await to.FlushAsync(cancel);
            Interlocked.Add(ref sender.BytesIn, read);
            Interlocked.Add(ref receiver.BytesOut, read);
        }
    }

    private Node NodeOf(string meshId, string nodeId) =>
        nodes.GetOrAdd((meshId, nodeId), _ => new Node(new RelayQuota(limits.MbpsPerNode, limits.GbPerDay, clock)));

    /// <summary>Ends every session <paramref name="nodeId"/> of <paramref name="meshId"/> is in or waiting on (a revoked node).</summary>
    public void Drop(string meshId, string nodeId)
    {
        if (nodes.TryGetValue((meshId, nodeId), out var node)) Interlocked.Exchange(ref node.Cut, new CancellationTokenSource()).Cancel();
    }

    /// <summary>Every node's counters so far, by mesh then NodeId.</summary>
    public IReadOnlyList<RelayNodeMetrics> Metrics() => nodes
        .Select(n => new RelayNodeMetrics(n.Key.Mesh, n.Key.Node, Interlocked.Read(ref n.Value.BytesIn), Interlocked.Read(ref n.Value.BytesOut),
            Interlocked.Read(ref n.Value.Sessions), Volatile.Read(ref n.Value.Active), Interlocked.Read(ref n.Value.Drops)))
        .OrderBy(m => m.MeshId, StringComparer.Ordinal).ThenBy(m => m.NodeId, StringComparer.Ordinal)
        .ToList();
}
