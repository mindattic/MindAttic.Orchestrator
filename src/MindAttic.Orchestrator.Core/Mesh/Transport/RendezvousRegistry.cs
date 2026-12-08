using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>One address a node can be reached at: <see cref="Kind"/> is <c>lan</c>, <c>public</c> or <c>relay</c>,
/// <see cref="Addr"/> is host:port.</summary>
public sealed record RendezvousCandidate(string Kind, string Addr);

/// <summary>A node's registration: its candidates, a free-form NAT hint, and when it last registered.</summary>
public sealed record RendezvousPresence(string NodeId, IReadOnlyList<RendezvousCandidate> Candidates, string? NatHint, DateTimeOffset SeenAt);

/// <summary>Tells a node to start hole punching toward <see cref="PeerNodeId"/> at <see cref="StartAt"/>, trying every one of the
/// peer's candidates at once; both sides get one with the same <see cref="SessionId"/>.</summary>
public sealed record PunchSignal(string SessionId, string PeerNodeId, IReadOnlyList<RendezvousCandidate> Candidates, string? NatHint, DateTimeOffset StartAt);

/// <summary>
/// The rendezvous's in-memory state (M.ORCH-T3697, docs/electron/mesh-transport.md section 6): each mesh's registered nodes and the
/// punch signals waiting for them. Every call names the caller's mesh (the mesh id of the root its certificate chains to), so a
/// node only ever sees nodes of its own mesh. A registration lapses <paramref name="presenceTtl"/> after its last refresh; its
/// waiting signals go with it.
/// </summary>
public sealed class RendezvousRegistry(TimeSpan presenceTtl, TimeProvider? clock = null)
{
    /// <summary>The candidate kinds a node may register.</summary>
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "lan", "public", "relay" };

    /// <summary>The most candidates one registration keeps, and the longest address or NAT hint it accepts.</summary>
    public const int MaxCandidates = 16, MaxText = 128;

    /// <summary>The most punch signals waiting for one node; older ones drop first.</summary>
    public const int MaxWaitingSignals = 16;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(string Mesh, string Node), RendezvousPresence> presences = new();
    private readonly ConcurrentDictionary<(string Mesh, string Node), Channel<PunchSignal>> signals = new();

    /// <summary>Records or refreshes <paramref name="nodeId"/>'s registration in <paramref name="meshId"/>. Unknown candidate kinds,
    /// empty or overlong addresses and duplicates are dropped; at most <see cref="MaxCandidates"/> are kept.</summary>
    public RendezvousPresence Register(string meshId, string nodeId, IEnumerable<RendezvousCandidate>? candidates, string? natHint)
    {
        var kept = (candidates ?? [])
            .Where(c => c is not null && c.Kind is not null && Kinds.Contains(c.Kind) && !string.IsNullOrWhiteSpace(c.Addr) && c.Addr.Length <= MaxText)
            .Select(c => c with { Addr = c.Addr.Trim() })
            .Distinct()
            .Take(MaxCandidates)
            .ToList();
        var hint = string.IsNullOrWhiteSpace(natHint) ? null : natHint.Length > MaxText ? natHint[..MaxText] : natHint;
        var presence = new RendezvousPresence(nodeId, kept, hint, clock.GetUtcNow());
        presences[(meshId, nodeId)] = presence;
        return presence;
    }

    /// <summary><paramref name="nodeId"/>'s live registration in <paramref name="meshId"/>, or null when it has none or it lapsed.</summary>
    public RendezvousPresence? Find(string meshId, string nodeId)
    {
        Sweep();
        return presences.TryGetValue((meshId, nodeId), out var presence) ? presence : null;
    }

    /// <summary>Every live registration in <paramref name="meshId"/> except <paramref name="selfNodeId"/>'s, by NodeId.</summary>
    public IReadOnlyList<RendezvousPresence> Peers(string meshId, string selfNodeId)
    {
        Sweep();
        return presences
            .Where(p => p.Key.Mesh == meshId && p.Key.Node != selfNodeId)
            .Select(p => p.Value)
            .OrderBy(p => p.NodeId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Asks <paramref name="fromNodeId"/> and <paramref name="peerNodeId"/> to punch toward each other, starting
    /// <paramref name="lead"/> from now so both signals arrive first. Returns the signal for the caller, or null when either side
    /// isn't registered in <paramref name="meshId"/> or the two are the same node.</summary>
    public PunchSignal? Punch(string meshId, string fromNodeId, string peerNodeId, TimeSpan lead)
    {
        if (fromNodeId == peerNodeId || Find(meshId, fromNodeId) is not { } from || Find(meshId, peerNodeId) is not { } peer) return null;
        var session = Guid.NewGuid().ToString("N");
        var startAt = clock.GetUtcNow() + lead;
        var toPeer = new PunchSignal(session, from.NodeId, from.Candidates, from.NatHint, startAt);
        var toFrom = new PunchSignal(session, peer.NodeId, peer.Candidates, peer.NatHint, startAt);
        Queue(meshId, peerNodeId).Writer.TryWrite(toPeer);
        Queue(meshId, fromNodeId).Writer.TryWrite(toFrom);
        return toFrom;
    }

    /// <summary>Takes every punch signal waiting for <paramref name="nodeId"/>, waiting up to <paramref name="wait"/> for one when none
    /// is; empty when the wait ends with nothing.</summary>
    public async Task<IReadOnlyList<PunchSignal>> TakeSignals(string meshId, string nodeId, TimeSpan wait, CancellationToken cancel = default)
    {
        var reader = Queue(meshId, nodeId).Reader;
        if (!Drain(reader, out var taken) && wait > TimeSpan.Zero)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(wait);
            try { await reader.WaitToReadAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            Drain(reader, out taken);
        }
        return taken;
    }

    /// <summary>Drops <paramref name="nodeId"/>'s registration in <paramref name="meshId"/> and the signals waiting for it (a revoked
    /// node).</summary>
    public void Drop(string meshId, string nodeId)
    {
        presences.TryRemove((meshId, nodeId), out _);
        signals.TryRemove((meshId, nodeId), out _);
    }

    /// <summary>Drops every registration older than the TTL, and the signals waiting for it.</summary>
    public void Sweep()
    {
        var cutoff = clock.GetUtcNow() - presenceTtl;
        foreach (var (key, presence) in presences)
            if (presence.SeenAt < cutoff && presences.TryRemove(new KeyValuePair<(string, string), RendezvousPresence>(key, presence)))
                signals.TryRemove(key, out _);
    }

    /// <summary>Writes every live registration to <paramref name="file"/> (atomically), so a restart can pick them up.</summary>
    public void Save(string file)
    {
        Sweep();
        var rows = presences.Select(p => new SnapshotRow(p.Key.Mesh, p.Value)).ToList();
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(rows, Json));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Reads registrations a <see cref="Save"/> wrote, keeping those still inside the TTL; a missing or unreadable file
    /// loads nothing. Returns how many it kept.</summary>
    public int Load(string file)
    {
        List<SnapshotRow>? rows;
        try { rows = File.Exists(file) ? JsonSerializer.Deserialize<List<SnapshotRow>>(File.ReadAllText(file), Json) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { rows = null; }
        foreach (var row in rows ?? [])
            if (row?.MeshId is not null && row.Presence?.NodeId is not null)
                presences.TryAdd((row.MeshId, row.Presence.NodeId), row.Presence with { Candidates = row.Presence.Candidates ?? [] });
        Sweep();
        return presences.Count;
    }

    private Channel<PunchSignal> Queue(string meshId, string nodeId) =>
        signals.GetOrAdd((meshId, nodeId), _ => Channel.CreateBounded<PunchSignal>(
            new BoundedChannelOptions(MaxWaitingSignals) { FullMode = BoundedChannelFullMode.DropOldest }));

    private static bool Drain(ChannelReader<PunchSignal> reader, out List<PunchSignal> taken)
    {
        taken = [];
        while (reader.TryRead(out var signal)) taken.Add(signal);
        return taken.Count > 0;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record SnapshotRow(string MeshId, RendezvousPresence Presence);
}
