using System.Diagnostics;
using System.Net;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// The MindAttic mesh transport as an <see cref="IMeshOverlay"/> (docs/electron/mesh-transport.md section 10, M.ORCH-T3706): its
/// peers are the roster's members joined with the link manager's links (<see cref="MeshOverlayPeer.Online"/> while a link is up),
/// each named by its machine with its NodeId as <see cref="MeshOverlayPeer.DnsName"/>. A transport connection is not an IP
/// address, so it has no addresses of its own, resolves no name to one, and owns no address range; it runs no ssh or file copy
/// either, which go over the deploy and file-transfer channels instead.
/// </summary>
public sealed class TransportOverlay(string selfNodeId, Func<RosterBody?> roster, Func<IReadOnlyList<IPeerLink>> links) : IMeshOverlay
{
    /// <summary>The overlay over <paramref name="manager"/>'s links and <paramref name="store"/>'s roster.</summary>
    public static TransportOverlay For(PeerConnectionManager manager, RosterStore store) =>
        new(manager.Self.NodeId, () => store.Roster, () => manager.Links);

    public MeshOverlayKind Kind => MeshOverlayKind.MindAtticTransport;

    public IReadOnlyList<IPAddress> SelfAddresses => [];

    public IReadOnlyList<MeshOverlayPeer> Peers()
    {
        if (roster() is not { } body) return [];
        var now = DateTimeOffset.UtcNow;
        var up = links().Where(l => l.IsOpen).Select(l => l.PeerNodeId).ToHashSet(StringComparer.Ordinal);
        return [.. body.Members
            .Where(m => m.NodeId != selfNodeId && !body.Refuses(m.NodeId, now))
            .Select(m => new MeshOverlayPeer(m.Machine, m.NodeId, [], up.Contains(m.NodeId), null, null, m.Machine))];
    }

    public Task<IPAddress?> ResolveAsync(string name, CancellationToken ct = default) => Task.FromResult<IPAddress?>(null);

    public bool IsOverlayAddress(IPAddress ip) => false;

    /// <summary>Up while a direct link is up, degraded while only relayed links are, down otherwise.</summary>
    public MeshOverlayHealth Health
    {
        get
        {
            var open = links().Where(l => l.IsOpen).ToList();
            if (open.Count == 0) return MeshOverlayHealth.Down;
            return open.All(l => l.Metrics.Path is PeerPaths.Relay or PeerPaths.RelayWs) ? MeshOverlayHealth.Degraded : MeshOverlayHealth.Up;
        }
    }

    public string? SelfDnsName => null;

    public string RemoteSelfAddressCommand => "";

    public ProcessStartInfo? SshStart(string user, string host, string remoteCommand) => null;

    public ProcessStartInfo? SendFilesStart(string peer, IReadOnlyList<string> files) => null;
}
