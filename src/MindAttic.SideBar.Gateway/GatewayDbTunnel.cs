using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The db tunnel on this node's mesh links (M.ORCH-T4512, docs/electron/mesh-transport.md section 9), from the
/// <c>--mesh-db-tunnel-*</c> arguments. On the machine <see cref="GatewayOptions.MeshDbTunnelHost"/> names it serves the
/// db-tunnel channel to roster members only, each connected to 127.0.0.1:<see cref="GatewayOptions.MeshDbTunnelTarget"/>; on
/// every other node it listens on 127.0.0.1:<see cref="GatewayOptions.MeshDbTunnelPort"/> and tunnels each connection over the
/// link to that machine. When the host named is the rendezvous (M.ORCH-T4661), which is no roster member, the link is one this
/// node keeps itself to the rendezvous's <c>/mesh/link</c>. Nothing listens beyond loopback.
/// </summary>
internal static class GatewayDbTunnel
{
    /// <summary>Serves or opens the tunnel <paramref name="options"/> configure; what to dispose on the way out, or null when this
    /// node opens none (no host set, or this node is the host).</summary>
    public static IAsyncDisposable? Start(PeerConnectionManager manager, GatewayOptions options, Action<string> log)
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
        if (NamedRendezvous(host, options.MeshTraversal.RendezvousUris, options.MeshRendezvousPort) is { } rendezvous)
            return new RendezvousLink(manager, rendezvous, options.MeshDbTunnelPort, log);
        var tunnel = DbTunnel.Listen(manager.Channels, () => Host() is { } member ? manager.Link(member.NodeId) : null, options.MeshDbTunnelPort, log);
        log($"db-tunnel: 127.0.0.1:{tunnel.Port} tunnels to {host}");
        return tunnel;
    }

    /// <summary><paramref name="host"/>, read as a rendezvous address at <paramref name="port"/>, when it is one of
    /// <paramref name="rendezvous"/>; else null. The database is on that box, so the tunnel never moves to another of them.</summary>
    internal static Uri? NamedRendezvous(string host, IReadOnlyList<Uri> rendezvous, int port) =>
        MeshTraversalOptions.RendezvousAddress(host, port) is { } named && rendezvous.Contains(named) ? named : null;

    /// <summary>The tunnel to the rendezvous: a <see cref="WssPeerLink"/> to its <c>/mesh/link</c>, dialled as the NodeId its
    /// certificate proves and redialled with the mesh's backoff whenever it drops, and the loopback listener riding it.</summary>
    private sealed class RendezvousLink : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly DbTunnel tunnel;
        private readonly Task keeping;
        private volatile IPeerLink? link;

        public RendezvousLink(PeerConnectionManager manager, Uri rendezvous, int port, Action<string> log)
        {
            tunnel = DbTunnel.Listen(manager.Channels, () => link is { IsOpen: true } up ? up : null, port, log);
            log($"db-tunnel: 127.0.0.1:{tunnel.Port} tunnels to the rendezvous at {rendezvous.Authority}");
            keeping = KeepAsync(manager, rendezvous, log, stop.Token);
        }

        private async Task KeepAsync(PeerConnectionManager manager, Uri rendezvous, Action<string> log, CancellationToken cancel)
        {
            var attempt = 0;
            string? nodeId = null;
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    nodeId ??= await NodeIdAsync(manager.Self, rendezvous, cancel);
                    var dialled = await WssPeerLink.DialAsync(rendezvous, nodeId, PeerPaths.Direct, manager.Self, manager.Options, cancel);
                    link = dialled;
                    log($"db-tunnel: link up to the rendezvous ({Short(nodeId)})");
                    var up = DateTimeOffset.UtcNow;
                    var reason = await dialled.Closed.WaitAsync(cancel);
                    link = null;
                    log($"db-tunnel: link to the rendezvous down: {reason}");
                    if (DateTimeOffset.UtcNow - up >= manager.Options.RetryMax) attempt = 0;
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
                catch (Exception e)
                {
                    // Learn the NodeId again next time, in case the rendezvous's certificate was replaced.
                    nodeId = null;
                    log($"db-tunnel: link to the rendezvous failed: {e.Message}");
                }
                try { await Task.Delay(PeerConnectionManager.Backoff(attempt++, manager.Options.RetryMin, manager.Options.RetryMax, Random.Shared.NextDouble()), cancel); }
                catch (OperationCanceledException) { break; }
            }
            if (link is { } open) await open.CloseAsync("closed");
        }

        /// <summary>The rendezvous's NodeId, from the certificate it proves (to the mesh root) on a TLS handshake with it.</summary>
        private static async Task<string> NodeIdAsync(PeerLinkSecurity self, Uri rendezvous, CancellationToken cancel)
        {
            using var client = new RendezvousClient(rendezvous, self, TimeSpan.FromSeconds(30));
            try { await client.PeersAsync(cancel); }
            catch (Exception) when (!cancel.IsCancellationRequested && client.ServerCertificate is not null) { }
            return client.ServerCertificate is { } certificate ? NodeKeys.NodeId(certificate)
                : throw new IOException("the rendezvous proved no mesh certificate");
        }

        private static string Short(string nodeId) => nodeId.Length > 8 ? nodeId[..8] : nodeId;

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            await keeping;
            await tunnel.DisposeAsync();
            stop.Dispose();
        }
    }
}
