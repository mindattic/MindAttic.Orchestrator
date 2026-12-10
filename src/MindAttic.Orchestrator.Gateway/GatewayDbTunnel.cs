using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// The db tunnel on this node's mesh links (M.ORCH-T4512, docs/electron/mesh-transport.md section 9), from the
/// <c>--mesh-db-tunnel-*</c> arguments. On the machine <see cref="GatewayOptions.MeshDbTunnelHost"/> names it serves the
/// db-tunnel channel to roster members only, each connected to 127.0.0.1:<see cref="GatewayOptions.MeshDbTunnelTarget"/>; on
/// every other node it listens on 127.0.0.1:<see cref="GatewayOptions.MeshDbTunnelPort"/> and tunnels each connection over the
/// link to that machine. Nothing listens beyond loopback.
/// </summary>
internal static class GatewayDbTunnel
{
    /// <summary>Serves or opens the tunnel <paramref name="options"/> configure; the listener to dispose on the way out, or null
    /// when this node opens none (no host set, or this node is the host).</summary>
    public static DbTunnel? Start(PeerConnectionManager manager, GatewayOptions options, Action<string> log)
    {
        var host = options.MeshDbTunnelHost.Trim();
        if (host.Length == 0) return null;
        var roster = new RosterStore(RosterStore.DefaultFile);
        RosterMember? Host() => roster.Roster?.Members.FirstOrDefault(m => string.Equals(m.Machine, host, StringComparison.OrdinalIgnoreCase));
        var self = string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase) || Host()?.NodeId == manager.Self.NodeId;
        if (self)
        {
            if (options.MeshDbTunnelTarget <= 0) return null;
            DbTunnel.Register(manager.Channels, node => roster.Roster?.Member(node) is not null && !roster.Refuses(node), options.MeshDbTunnelTarget, log);
            log($"db-tunnel: serving roster members to SQL on 127.0.0.1:{options.MeshDbTunnelTarget}");
            return null;
        }
        if (options.MeshDbTunnelPort <= 0) return null;
        var tunnel = DbTunnel.Listen(manager.Channels, () => Host() is { } member ? manager.Link(member.NodeId) : null, options.MeshDbTunnelPort, log);
        log($"db-tunnel: 127.0.0.1:{tunnel.Port} tunnels to {host}");
        return tunnel;
    }
}
