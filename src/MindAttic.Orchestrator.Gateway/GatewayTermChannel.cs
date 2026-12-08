using Microsoft.AspNetCore.Http;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// Serves term-stream channels on this node's mesh links (M.ORCH-T3705): an enrolled peer attaches to a session here as a mesh peer
/// does today with its peer token (the owner, peer scope), named by its machine in the roster, through the same
/// <see cref="GatewayApp.ServeStreamAsync"/> as <c>/sessions/{id}/stream</c>: the ACL, sharing, audit and bridge don't fork. The
/// stream ends when the roster refuses the peer's node.
/// </summary>
internal static class GatewayTermChannel
{
    public static void Register(ChannelRegistry channels, GatewayServices g, Func<string, string?> machineOf, Func<string, bool> refuses) =>
        TermStreamChannel.Register(channels, (request, cancel) =>
        {
            var node = request.PeerNodeId;
            var name = machineOf(node) is { Length: > 0 } machine ? machine : node;
            var who = new GatewayPrincipal(g.Options.Owner, GatewayScopes.Peer, DateTime.MaxValue, name);
            return GatewayApp.ServeStreamAsync(g, who, null, () => refuses(node) ? "the mesh roster refuses its node" : null, request.SessionId,
                request.Watch ? GatewayScopes.Watch : null, "mesh:" + name, _ => request.AcceptAsync(cancel),
                status => request.RefuseAsync(Reason(status), cancel), cancel);
        }, node => !refuses(node));

    /// <summary>The route's status as a refusal's reason: not found, not shared and not allowed stay alike, as there.</summary>
    internal static string Reason(int status) => status switch
    {
        StatusCodes.Status409Conflict => "single-viewer host (protocol 1)",
        StatusCodes.Status502BadGateway => "the session's pipe couldn't be opened",
        _ => "no such session",
    };
}
