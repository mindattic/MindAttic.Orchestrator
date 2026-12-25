using System.Net.WebSockets;
using MindAttic.SideBar.Mesh.Transport;

namespace MindAttic.SideBar.Rendezvous.Relay;

/// <summary>
/// <c>GET /relay/{session}?peer=&lt;NodeId&gt;</c> (M.ORCH-T3698): a WebSocket on the rendezvous's mutual-TLS port that
/// <see cref="RelayHub"/> pairs with the peer's mirror-image request and splices to it. The caller is whoever its certificate
/// names, after <see cref="RendezvousGate"/> admitted it in the handshake. Only NodeIds, the session id and byte counts are
/// logged, never what is relayed.
/// </summary>
internal static class RelayEndpoint
{
    public static void MapRelay(this WebApplication app, RelayHub hub, Func<HttpContext, (string MeshId, string NodeId)?> caller)
    {
        var log = app.Logger;
        app.Map("/relay/{session}", async (HttpContext http, string session, string? peer) =>
        {
            if (caller(http) is not { } me) return Results.Unauthorized();
            if (!http.WebSockets.IsWebSocketRequest) return Results.BadRequest();
            if (!RelayHub.IsSessionId(session) || string.IsNullOrEmpty(peer) || peer.Length > 64) return Results.BadRequest();
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            await using var stream = WebSocketStream.Create(socket, WebSocketMessageType.Binary);
            log.LogInformation("relay {NodeId} -> {Peer} session {Session} joined", me.NodeId, peer, session);
            var outcome = await hub.JoinAsync(me.MeshId, me.NodeId, peer, session, stream, http.RequestAborted);
            log.LogInformation("relay {NodeId} -> {Peer} session {Session} ended: {Outcome}", me.NodeId, peer, session, outcome);
            if (socket.State == WebSocketState.Open)
            {
                var status = outcome == RelayOutcome.Closed ? WebSocketCloseStatus.NormalClosure : WebSocketCloseStatus.PolicyViolation;
                try { await socket.CloseOutputAsync(status, outcome.ToString(), CancellationToken.None); }
                catch (WebSocketException) { }
            }
            return Results.Empty;
        }).DisableRequestTimeout();
    }
}
