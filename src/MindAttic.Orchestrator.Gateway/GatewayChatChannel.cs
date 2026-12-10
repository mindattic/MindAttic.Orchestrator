using System.Text;
using Microsoft.AspNetCore.Http;
using MindAttic.Orchestrator.Mesh.Transport;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>
/// Serves chat-session channels on this node's mesh links (M.ORCH-T4735): an enrolled peer attaches to a chat here as the owner,
/// peer scope, named by its machine in the roster, through the same <see cref="GatewayApp.ServeChatStreamAsync"/> as
/// <c>/chats/{id}/stream</c>: the ACL, sharing, method rules and audit don't fork. The stream ends when the roster refuses the
/// peer's node.
/// </summary>
internal static class GatewayChatChannel
{
    public static void Register(ChannelRegistry channels, GatewayServices g, Func<string, string?> machineOf, Func<string, bool> refuses) =>
        ChatSessionChannel.Register(channels, (request, cancel) =>
        {
            var node = request.PeerNodeId;
            var name = machineOf(node) is { Length: > 0 } machine ? machine : node;
            var who = new GatewayPrincipal(g.Options.Owner, GatewayScopes.Peer, DateTime.MaxValue, name);
            return GatewayApp.ServeChatStreamAsync(g, who, null, () => refuses(node) ? "the mesh roster refuses its node" : null, request.ChatId,
                null, "mesh:" + name, async _ => new Viewer(await request.AcceptAsync(cancel).ConfigureAwait(false)),
                status => request.RefuseAsync(Reason(status), cancel), cancel);
        }, node => !refuses(node));

    /// <summary>The route's status as a refusal's reason: not found, not shared and not allowed stay alike, as there.</summary>
    internal static string Reason(int status) => status switch
    {
        StatusCodes.Status503ServiceUnavailable => "ChatHost isn't running",
        StatusCodes.Status502BadGateway => "ChatHost couldn't be reached",
        _ => "no such chat",
    };

    private sealed class Viewer(PeerChannel channel) : IChatStreamViewer
    {
        public Task SendAsync(string text, CancellationToken cancel) => channel.SendAsync(Encoding.UTF8.GetBytes(text), cancel).AsTask();

        public async Task<string?> ReceiveAsync(CancellationToken cancel) =>
            await channel.ReceiveAsync(cancel).ConfigureAwait(false) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

        public Task CloseAsync(string? revoked) => channel.DisposeAsync().AsTask();

        public ValueTask DisposeAsync() => channel.DisposeAsync();
    }
}
