using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Rendezvous;

/// <summary>
/// The db tunnel's serving half on the rendezvous (M.ORCH-T4647, docs/electron/mesh-transport.md section 9): under option (a)
/// (M.ORCH-T4506) the database's machine runs only the rendezvous, so it serves the db-tunnel channel the Gateway would
/// (M.ORCH-T4512). With <c>--db-tunnel-target</c> set, <c>GET /mesh/link</c> takes a member's mesh link as a Gateway's does: the
/// WebSocket needs no client certificate, and inside it mutual TLS with the rendezvous's own mesh certificate proves who the member
/// is, which must belong to the rendezvous's own mesh and not be refused by that mesh's roster. Each db-tunnel channel on such a
/// link is connected, through <see cref="DbTunnel.Register"/>, to 127.0.0.1:<c>--db-tunnel-target</c>. Only NodeIds and outcomes
/// are logged, never a tunnelled byte.
/// </summary>
internal static class DbTunnelEndpoint
{
    public const string Route = "/mesh/link";

    /// <summary>Maps <see cref="Route"/> and serves the tunnel to <paramref name="sqlPort"/> for members of the mesh of
    /// <paramref name="certs"/>' first certificate (the rendezvous's, with its issuer's after it).</summary>
    public static PeerConnectionManager MapDbTunnel(this WebApplication app, X509Certificate2 serverCert, X509Certificate2Collection certs,
        IReadOnlyList<X509Certificate2> roots, RendezvousRosters rosters, int sqlPort, RendezvousLimits limits)
    {
        var log = app.Logger;
        var meshId = NodeCertificate.ReadSan(serverCert)?.MeshId
            ?? throw new InvalidOperationException("the rendezvous certificate names no mesh node");
        var root = roots.FirstOrDefault(r => MeshCa.MeshId(r) == meshId)
            ?? throw new InvalidOperationException("--db-tunnel-target needs the root of the rendezvous's own mesh among --root");
        bool Refuses(string nodeId) => rosters.Refuses(meshId, nodeId);
        var context = SslStreamCertificateContext.Create(serverCert, new X509Certificate2Collection(certs.Skip(1).ToArray()), offline: true);
        var security = new PeerLinkSecurity(NodeKeys.NodeId(serverCert), context, new PeerValidator(root, Refuses), Refuses);
        var manager = new PeerConnectionManager(security, PeerLinkOptions.Default, message => log.LogInformation("{Message}", message));
        DbTunnel.Register(manager.Channels, node => !Refuses(node), sqlPort, message => log.LogInformation("{Message}", message));

        app.MapGet(Route, async (HttpContext http) =>
        {
            if (!http.WebSockets.IsWebSocketRequest) return Results.BadRequest();
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            var stream = WebSocketStream.Create(socket, WebSocketMessageType.Binary);
            var member = false;
            await manager.AcceptWssAsync(stream, http.RequestAborted, () => { member = true; limits.Admitted(http); });
            if (!member) limits.Refused(http);
            return Results.Empty;
        }).DisableRequestTimeout();
        log.LogInformation("db-tunnel: serving mesh {MeshId} members to SQL on 127.0.0.1:{Port}", meshId, sqlPort);
        return manager;
    }
}
