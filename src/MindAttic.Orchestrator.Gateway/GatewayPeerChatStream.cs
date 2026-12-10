using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// A peer's chat over its mesh link at <c>GET /mesh/peers/{machine}/chats/{id}/stream</c> (M.ORCH-T4732): this machine's dashboard
/// opens a chat another node's ChatHost holds through this gateway, which opens the link's chat-session channel
/// (<see cref="ChatSessionChannel.OpenAsync"/>) before it upgrades, then relays JSON-RPC text messages both ways between the accepted
/// WebSocket and that channel. The peer's <see cref="GatewayChatChannel"/> applies the chat ACL, sharing and method rules; this end
/// adds none and never reads a message's body beyond its method. A machine the roster doesn't name (or refuses) answers 404, no
/// link 502, the peer's refusal 404.
/// </summary>
internal static class GatewayPeerChatStream
{
    public const string Route = "/mesh/peers/{machine}/chats/{id}/stream";

    /// <summary>The route's connector on a node enrolled in the mesh: <paramref name="machine"/> to its NodeId through the roster's
    /// members that aren't refused, then that peer's chat-session channel; null when the roster names no such member.</summary>
    public static Func<string, string, CancellationToken, Task<PeerChannel?>> For(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager, () => roster.Roster);
    }

    public static Func<string, string, CancellationToken, Task<PeerChannel?>> For(PeerConnectionManager? manager, Func<RosterBody?> roster) =>
        async (machine, id, cancel) =>
        {
            var body = roster();
            var now = DateTimeOffset.UtcNow;
            if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)) is not { } member)
                return null;
            if (manager?.Link(member.NodeId) is not { } link) throw new NoPeerLinkException(machine);
            return await ChatSessionChannel.OpenAsync(manager.Channels, link, id, cancel).ConfigureAwait(false);
        };

    /// <summary>Opens the peer's chat, answers its status when that fails, else accepts the WebSocket and relays messages until either
    /// side closes. The caller has already checked who may.</summary>
    public static async Task ServeAsync(HttpContext http, GatewayServices g, string machine, string id)
    {
        if (g.PeerChat is not { } connect) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        PeerChannel? peer;
        try { peer = await connect(machine, id, http.RequestAborted).ConfigureAwait(false); }
        catch (StreamRefusedException) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        catch (Exception ex) when (ex is NoPeerLinkException or ChannelRefusedException or IOException)
        {
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        if (peer is null) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        await using (peer.ConfigureAwait(false))
        {
            // No compression, as /chats/{id}/stream: typed chat text beside secrets on one compressed stream is the CRIME/BREACH shape.
            await using var local = new GatewayApp.WebSocketChatViewer(await http.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false));
            g.Log.Write($"peer chat stream to {TermProtocol.Sanitize(machine)} chat {TermProtocol.Sanitize(id)} opened");
            await PumpAsync(local, peer, http.RequestAborted).ConfigureAwait(false);
            await local.CloseAsync(null).ConfigureAwait(false);
            g.Log.Write($"peer chat stream to {TermProtocol.Sanitize(machine)} chat {TermProtocol.Sanitize(id)} closed");
        }
    }

    /// <summary>Relays text messages both ways between <paramref name="local"/> and <paramref name="peer"/> until either ends,
    /// dropping the viewer's in-band <c>gateway.refreshToken</c> calls, which the link has no credential for.</summary>
    internal static async Task PumpAsync(IChatStreamViewer local, PeerChannel peer, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var up = Task.Run(async () =>
        {
            while (await local.ReceiveAsync(stop.Token).ConfigureAwait(false) is { } text)
                if (!IsRefresh(text)) await peer.SendAsync(Encoding.UTF8.GetBytes(text), stop.Token).ConfigureAwait(false);
        });
        var down = Task.Run(async () =>
        {
            while (await peer.ReceiveAsync(stop.Token).ConfigureAwait(false) is { } bytes)
                await local.SendAsync(Encoding.UTF8.GetString(bytes), stop.Token).ConfigureAwait(false);
        });
        await Task.WhenAny(up, down).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(up, down).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidDataException or WebSocketException or ObjectDisposedException) { }
    }

    private static bool IsRefresh(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject frame && frame["method"] is JsonValue m && m.TryGetValue<string>(out var name)
                && name == GatewayApp.ChatRefreshMethod;
        }
        catch (JsonException) { return false; }
    }
}
