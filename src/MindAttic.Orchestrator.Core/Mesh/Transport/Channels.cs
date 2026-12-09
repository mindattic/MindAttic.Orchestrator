using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>The order a link's carrier sends channels' bytes in when more than one is waiting: lower first. On the WebSocket
/// carrier <see cref="LinkMux"/> keeps it; on QUIC each channel is its own stream with QUIC's own flow control.</summary>
public enum ChannelPriority
{
    Highest = 0,
    High = 1,
    Normal = 2,
    Low = 3,
}

/// <summary>One kind of channel (docs/electron/mesh-transport.md section 9): its name, its priority and whether a link carries at
/// most one of it at a time.</summary>
public sealed record ChannelKind(string Name, ChannelPriority Priority, bool OnePerLink);

/// <summary>
/// The channel kinds a peer link carries (M.ORCH-T3702, docs/electron/mesh-transport.md section 9). rpc and ui-sync go before
/// the streams, and the streams before bulk file-transfer and deploy, so a big file never stalls a keystroke. roster is the
/// signed roster's exchange (<see cref="RosterGossip"/>, M.ORCH-T3795), one channel per exchange; capacity is a node's published
/// capacity (<see cref="CapacityExchange"/>, M.ORCH-T3800), likewise. gateway carries one call to the peer's gateway and its answer
/// (<see cref="PeerHttp"/>, M.ORCH-T4458), many at once on a link where rpc carries one.
/// </summary>
public static class ChannelKinds
{
    public static readonly ChannelKind Rpc = new("rpc", ChannelPriority.Highest, true);
    public static readonly ChannelKind UiSync = new("ui-sync", ChannelPriority.High, true);
    public static readonly ChannelKind Roster = new("roster", ChannelPriority.High, false);
    public static readonly ChannelKind Capacity = new("capacity", ChannelPriority.High, false);
    public static readonly ChannelKind Gateway = new("gateway", ChannelPriority.Normal, false);
    public static readonly ChannelKind TermStream = new("term-stream", ChannelPriority.Normal, false);
    public static readonly ChannelKind ChatSession = new("chat-session", ChannelPriority.Normal, false);
    public static readonly ChannelKind DbTunnel = new("db-tunnel", ChannelPriority.Normal, false);
    public static readonly ChannelKind FileTransfer = new("file-transfer", ChannelPriority.Low, false);
    public static readonly ChannelKind Deploy = new("deploy", ChannelPriority.Low, false);

    public static IReadOnlyList<ChannelKind> All { get; } = [Rpc, UiSync, Roster, Capacity, Gateway, TermStream, ChatSession, DbTunnel, FileTransfer, Deploy];

    /// <summary>The kind named <paramref name="name"/>, or null for a name this build doesn't know.</summary>
    public static ChannelKind? Find(string? name) => All.FirstOrDefault(k => k.Name == name);
}

/// <summary>The channel layer's numbers, each a bounded setting (docs/electron/mesh-transport.md section 13): the credit window
/// each mux stream grants its sender, the largest channel message, how long a channel's open may take, and how many channels a
/// peer may hold open on one link.</summary>
public sealed record ChannelOptions(int Window, int MaxMessage, TimeSpan OpenTimeout, int MaxPerLink)
{
    public static ChannelOptions From(OrchestratorSettings s) => new(
        s.MeshChannelWindowKb * 1024,
        s.MeshChannelMessageKb * 1024,
        TimeSpan.FromSeconds(s.MeshChannelOpenSeconds),
        s.MeshChannelsPerLink);

    public static ChannelOptions Default { get; } = From(new OrchestratorSettings());
}

/// <summary>A link stream whose bytes the carrier can send ahead of or behind other streams'; set before the first write.</summary>
internal interface IPrioritizedStream
{
    ChannelPriority Priority { get; set; }
}

/// <summary>Why a channel wasn't opened: the peer refused it (unknown kind, not allowed, one already open, too many) or didn't
/// answer in time.</summary>
public sealed class ChannelRefusedException(string kind, string reason) : IOException($"the peer refused the {kind} channel: {reason}")
{
    public string Kind { get; } = kind;
    public string Reason { get; } = reason;
}
