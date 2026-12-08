using System.Net.WebSockets;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>No peer link carries the stream: the peer has no live link here, or its channel couldn't be had.</summary>
internal sealed class NoPeerLinkException(string machine) : Exception($"no mesh link to {machine}");

/// <summary>
/// A peer's session over its mesh link at <c>GET /mesh/peers/{machine}/sessions/{id}/stream</c> (M.ORCH-T3880,
/// docs/electron/mesh-transport.md section 9): this machine's dashboard attaches to a session another node hosts through
/// this gateway, which opens the link's term-stream channel (<see cref="TermStreamChannel.ConnectAsync"/>) before it upgrades,
/// then pumps TermHost frames both ways between the accepted WebSocket and that channel, as <c>/sessions/{id}/stream</c> would.
/// A machine the roster doesn't name (or refuses) answers 404, no link 502, the peer's refusal 404.
/// </summary>
internal static class GatewayPeerStream
{
    public const string Route = "/mesh/peers/{machine}/sessions/{id}/stream";

    /// <summary>The route's connector on a node enrolled in the mesh: <paramref name="machine"/> to its NodeId through the roster's
    /// members that aren't refused, then that peer's term stream; null when the roster names no such member.</summary>
    public static Func<string, string, bool, CancellationToken, Task<Stream?>> For(PeerConnectionManager manager)
    {
        var roster = new RosterStore(RosterStore.DefaultFile);
        return For(manager, () => roster.Roster);
    }

    public static Func<string, string, bool, CancellationToken, Task<Stream?>> For(PeerConnectionManager? manager, Func<RosterBody?> roster) =>
        async (machine, id, watch, cancel) =>
        {
            var body = roster();
            var now = DateTimeOffset.UtcNow;
            if (body?.Members.FirstOrDefault(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !body.Refuses(m.NodeId, now)) is not { } member)
                return null;
            return await TermStreamChannel.ConnectAsync(manager, member.NodeId, id, watch, _ => throw new NoPeerLinkException(machine), cancel).ConfigureAwait(false);
        };

    /// <summary>Opens the peer's stream, answers its status when that fails, else accepts the WebSocket and pumps frames until either
    /// side closes. The caller has already checked who may.</summary>
    public static async Task ServeAsync(HttpContext http, GatewayServices g, string machine, string id, bool watch)
    {
        if (g.PeerStream is not { } connect) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        Stream? peer;
        try { peer = await connect(machine, id, watch, http.RequestAborted).ConfigureAwait(false); }
        catch (StreamRefusedException) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        catch (Exception ex) when (ex is NoPeerLinkException or ChannelRefusedException or IOException)
        {
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        if (peer is null) { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        await using (peer.ConfigureAwait(false))
        {
            using var socket = await http.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            await using var local = new WebSocketFrameStream(socket);
            g.Log.Write($"peer stream to {TermProtocol.Sanitize(machine)} session {TermProtocol.Sanitize(id)} opened{(watch ? " (watch)" : "")}");
            await PumpAsync(local, peer, http.RequestAborted).ConfigureAwait(false);
        }
    }

    /// <summary>Copies TermHost frames both ways between <paramref name="a"/> and <paramref name="b"/> until either ends, each frame
    /// as read (a Hello's flags included), dropping <see cref="TermFrameKind.RefreshToken"/>, which the link has no credential for.</summary>
    public static async Task PumpAsync(Stream a, Stream b, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var one = CopyAsync(a, b, stop.Token);
        var other = CopyAsync(b, a, stop.Token);
        await Task.WhenAny(one, other).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(one, other).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or EndOfStreamException or InvalidDataException or WebSocketException or ObjectDisposedException) { }
    }

    private static async Task CopyAsync(Stream from, Stream to, CancellationToken cancel)
    {
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                var (kind, payload) = await TermProtocol.ReadFrameAsync(from, cancel).ConfigureAwait(false);
                if (kind == TermFrameKind.RefreshToken) continue;
                await to.WriteAsync(TermProtocol.Frame(kind, payload), cancel).ConfigureAwait(false);
                await to.FlushAsync(cancel).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or EndOfStreamException or InvalidDataException or WebSocketException or ObjectDisposedException) { }
    }
}
