using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.UiHost.Chats;

/// <summary>Opens mesh machine <c>machine</c>'s chat <c>chatId</c> over this machine's own gateway; throws when it can't be opened.
/// UiHost's is <see cref="PeerChatSocket.OpenAsync"/>; register another as a singleton to open elsewhere (tests).</summary>
public delegate Task<WebSocket> PeerChatOpen(string machine, string chatId, CancellationToken ct);

/// <summary>
/// UiHost's <c>/peer-chat</c> WebSocket (M.ORCH-T4784): a frontend opens it for (machine, chatId), the first text frame being
/// <c>{token, machine, chatId}</c> with the same launch token <c>/ui</c>'s <c>session.hello</c> proves, and every message after is
/// piped both ways, untouched, to <see cref="GatewayClient.OpenPeerChatAsync"/>, so <c>chat.history</c>, <c>chat.subscribe</c> and
/// <c>chat.send</c> reach the owning node's ChatHost through its gateway, which decides the chat's ACL. UiHost reads no message's
/// body and logs only the machine and chat id. Refusals close with the kit's codes (4400 bad first frame, 4401 token, 4408 no first
/// frame in time) or 4404 when the chat can't be reached.
/// <para>
/// This is a plain route, not a <c>cmd.*</c> method, and is not in <see cref="CallerRoles.RemoteAllowed"/>: a remote caller must not
/// drive another machine's chat through this node, so a Gateway relay forwards no <c>/peer-chat</c> and a peer chat opens only for a
/// frontend on this machine that holds the launch token.
/// </para>
/// </summary>
public static class PeerChatSocket
{
    /// <summary>The WebSocket path a chat page opens a peer's chat through.</summary>
    public const string Path = "/peer-chat";

    /// <summary>The chat can't be reached: no link, a refusal, or no such machine or chat.</summary>
    public const int NoChatCode = 4404;

    /// <summary>The longest machine name or chat id taken.</summary>
    public const int MaxName = 128;

    private const int HelloBytes = 4096;
    private const int ChunkBytes = 16 * 1024;

    /// <summary>Maps <see cref="Path"/>; call after <c>MapElectronHost</c>, which turns WebSockets on.</summary>
    public static WebApplication MapPeerChatSocket(this WebApplication app)
    {
        app.Map(Path, HandleAsync);
        return app;
    }

    /// <summary>The chat on this machine's own gateway, over its owner token and the pinned certificate.</summary>
    public static async Task<WebSocket> OpenAsync(string machine, string chatId, CancellationToken ct)
    {
        if (GatewayClient.LocalRemote() is not { } local) throw new InvalidOperationException("This machine's gateway isn't running.");
        using var client = new GatewayClient(local);
        return await client.OpenPeerChatAsync(machine, chatId, ct);
    }

    private static async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var services = context.RequestServices;
        var options = services.GetRequiredService<ElectronHostOptions>();
        var token = services.GetRequiredService<LaunchToken>();
        var open = services.GetService<PeerChatOpen>() ?? OpenAsync;
        var log = OrchestratorLog.For(UiHostOptions.Component);
        var ct = context.RequestAborted;

        using var page = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = options.KeepAliveInterval,
            KeepAliveTimeout = options.KeepAliveTimeout,
        });

        (string Token, string Machine, string ChatId)? hello;
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            waiting.CancelAfter(options.HelloTimeout);
            try
            {
                var (type, count, buffer) = await ReceiveHelloAsync(page, waiting.Token);
                if (type == WebSocketMessageType.Close) return;
                hello = type == WebSocketMessageType.Text && count > 0 ? Parse(Encoding.UTF8.GetString(buffer, 0, count)) : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await CloseAsync(page, HostCloseCodes.HelloTimeout, "hello timeout");
                return;
            }
        }
        if (hello is not { } request)
        {
            await CloseAsync(page, HostCloseCodes.BadHello, "expected {token, machine, chatId}");
            return;
        }
        if (!token.Verify(request.Token))
        {
            log.Warning("A peer chat socket was refused: wrong or missing token");
            await CloseAsync(page, HostCloseCodes.Unauthorized, "unauthorized");
            return;
        }

        WebSocket peer;
        try { peer = await open(request.Machine, request.ChatId, ct); }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            log.Information("A peer chat socket found no chat {Chat:l} on {Machine:l}: {Reason:l}", request.ChatId, request.Machine, ex.Message);
            await CloseAsync(page, NoChatCode, ex is HttpRequestException ? ex.Message : "no such chat");
            return;
        }

        using (peer)
        {
            log.Information("A peer chat socket opened chat {Chat:l} on {Machine:l}", request.ChatId, request.Machine);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var toPeer = PipeAsync(page, peer, both.Token);
            var toPage = PipeAsync(peer, page, both.Token);
            await Task.WhenAny(toPeer, toPage);
            both.Cancel();
            try { await Task.WhenAll(toPeer, toPage); }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException) { }
            await CloseAsync(page, (int)WebSocketCloseStatus.NormalClosure, "closed");
            await CloseAsync(peer, (int)WebSocketCloseStatus.NormalClosure, "closed");
            log.Information("A peer chat socket closed chat {Chat:l} on {Machine:l}", request.ChatId, request.Machine);
        }
    }

    /// <summary>Forwards each message of <paramref name="from"/> to <paramref name="to"/>, chunk by chunk and kept whole, until
    /// either closes. Nothing is read or kept of a message's body.</summary>
    private static async Task PipeAsync(WebSocket from, WebSocket to, CancellationToken ct)
    {
        var buffer = new byte[ChunkBytes];
        while (from.State == WebSocketState.Open && to.State == WebSocketState.Open)
        {
            var received = await from.ReceiveAsync(buffer, ct);
            if (received.MessageType == WebSocketMessageType.Close) return;
            await to.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, ct);
        }
    }

    private static async Task<(WebSocketMessageType Type, int Count, byte[] Buffer)> ReceiveHelloAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[HelloBytes];
        var count = 0;
        while (count < buffer.Length)
        {
            var received = await socket.ReceiveAsync(buffer.AsMemory(count), ct);
            if (received.MessageType == WebSocketMessageType.Close) return (WebSocketMessageType.Close, 0, buffer);
            count += received.Count;
            if (received.EndOfMessage) return (received.MessageType, count, buffer);
        }
        return (WebSocketMessageType.Text, 0, buffer);
    }

    private static (string Token, string Machine, string ChatId)? Parse(string json)
    {
        JsonObject? frame;
        try { frame = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
        return frame is not null && Text(frame["token"]) is { Length: > 0 } token
            && Text(frame["machine"]) is { Length: > 0 and <= MaxName } machine
            && Text(frame["chatId"]) is { Length: > 0 and <= MaxName } chatId ? (token, machine, chatId) : null;
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static async Task CloseAsync(WebSocket socket, int code, string reason)
    {
        try { await socket.CloseOutputAsync((WebSocketCloseStatus)code, reason, CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }
}
