using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>The viewer's end of a chat stream: a WebSocket on <c>/chats/{id}/stream</c> or a mesh link's chat-session channel.</summary>
internal interface IChatStreamViewer : IChatHostChannel
{
    /// <summary>Ends the stream; <paramref name="revoked"/> names why when its access was taken away.</summary>
    Task CloseAsync(string? revoked);
}

/// <summary>
/// A chat's stream (M.ORCH-T4735): <c>GET /chats/{id}/stream</c> and <see cref="GatewayChatChannel"/> both run
/// <see cref="ServeChatStreamAsync"/>, which proxies the viewer to its own ChatHost connection after the ACL check. Deny by default:
/// a viewer's frame passes only when it is a <c>chat.*</c> call whose <c>params.chatId</c> is the stream's chat and its method is one
/// the access allows; anything else gets a Forbidden error (code 1006) and never reaches ChatHost. ChatHost's frames go back as they
/// are, except one naming another chat. Audited by who and which method, never tokens or chat text.
/// </summary>
internal static partial class GatewayApp
{
    private const int ChatForbidden = 1006, MaxChatFrame = 1 << 20, MaxAuditedChatRefusals = 20;

    private static readonly HashSet<string> ChatWatchMethods = new(StringComparer.Ordinal)
        { "chat.subscribe", "chat.unsubscribe", "chat.history" };

    private static readonly HashSet<string> ChatInteractMethods = new(StringComparer.Ordinal)
        { "chat.send", "chat.interrupt", "chat.dequeue", "chat.respond", "chat.permission.respond", "chat.question.respond" };

    private static void MapChatStream(WebApplication app, GatewayServices g) =>
        app.Map("/chats/{id}/stream", async (HttpContext http, string id) =>
        {
            try
            {
                var token = BearerToken(http);
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http));
                    http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
                // No compression: typed chat text beside secrets on one compressed stream is the CRIME/BREACH shape (T934/T935).
                await ServeChatStreamAsync(g, who, new StreamCredential(token!, who), null, id, http.Request.Query["mode"],
                    http.Connection.RemoteIpAddress?.ToString() ?? "?",
                    async _ => new WebSocketChatViewer(await http.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false)),
                    status =>
                    {
                        http.Response.StatusCode = status;
                        return Task.CompletedTask;
                    }, http.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, $"streaming chat {TermProtocol.Sanitize(id)} failed; contained");
                if (!http.Response.HasStarted) http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        });

    /// <summary>
    /// A chat's stream, after its viewer was authenticated (as <paramref name="who"/>): with a token (<paramref name="credential"/>,
    /// checked again every <see cref="GatewayServices.AuditInterval"/>) or as a mesh peer whose node <paramref name="nodeRefused"/>
    /// says when the roster no longer takes. Not found, not shared and no grant all answer 404; 503 while ChatHost is down, 502 when
    /// its connection can't be opened. <paramref name="accept"/> takes the viewer for the access granted.
    /// </summary>
    internal static async Task ServeChatStreamAsync(GatewayServices g, GatewayPrincipal who, StreamCredential? credential, Func<string?>? nodeRefused,
        string id, string? requestedMode, string from, Func<GatewayAccess, Task<IChatStreamViewer>> accept, Func<int, Task> refuse, CancellationToken cancel)
    {
        if (await ChatListAsync(g, cancel).ConfigureAwait(false) is not { } chats)
        {
            await refuse(StatusCodes.Status503ServiceUnavailable).ConfigureAwait(false);
            return;
        }
        var chat = chats.FirstOrDefault(c => string.Equals(c.ChatId, id, StringComparison.Ordinal));
        var record = chat is null ? null : ChatRecord(chat);
        var meshPeer = PeerOf(who) is not null;
        bool Shared() => record is not null && g.Broadcast.Current.IsSharedWith(record.Id, meshPeer);
        var shared = Shared();
        var (access, decision, consent) = record is null || !shared ? (GatewayAccess.None, new GatewayDecision(GatewayAccess.None), ConsentState.None)
            : Access(g, who.Subject, who.Scope, record, requestedMode);
        // As a session's stream: another member's interact grant, first used, asks the chat's owner; the viewer watches meanwhile.
        if (record is not null && access == GatewayAccess.Watch && decision is { ConsentKey: { } key, SessionOwner: { } sessionOwner }
            && consent == ConsentState.None && who.Scope == GatewayScopes.Interact
            && !string.Equals(requestedMode, GatewayScopes.Watch, StringComparison.OrdinalIgnoreCase)
            && g.Consents.Ask(key, sessionOwner, TermMemberKeys.Normalize(who.Subject), record.Id, g.Grants.Hub?.ConsentWindow ?? TimeSpan.FromSeconds(TermHubPolicy.DefaultConsentSeconds)) is { } asked)
        {
            g.Log.Write($"consent {asked.Id}: asked {sessionOwner} whether {who.Subject} may type into chat {record.Id}; watching until they answer");
            g.Audit.Write(Record(g, TermGatewayAudit.Consent, who.Subject, record.Id, GatewayScopes.Watch, from, detail: $"asked {sessionOwner}"));
        }
        if (record is null || access == GatewayAccess.None)
        {
            g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, TermProtocol.Sanitize(id), "none", from,
                detail: record is null ? "chat stream: no such chat" : !shared ? "chat stream: not shared" : "chat stream: no grant"));
            await refuse(StatusCodes.Status404NotFound).ConfigureAwait(false);
            return;
        }

        IChatHostChannel? upstream = null;
        try
        {
            (upstream, var hostToken) = await g.ChatHost.ConnectAsync(cancel).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            if (await ChatHelloAsync(upstream, hostToken, timeout.Token).ConfigureAwait(false) is { } why)
            {
                await upstream.DisposeAsync().ConfigureAwait(false);
                g.Log.Write($"chat stream {record.Id}: {why}");
                await refuse(StatusCodes.Status502BadGateway).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            if (upstream is not null) await upstream.DisposeAsync().ConfigureAwait(false);
            g.Log.Write($"ChatHost isn't reachable for chat stream {record.Id}: {ex.GetType().Name}");
            await refuse(StatusCodes.Status502BadGateway).ConfigureAwait(false);
            return;
        }

        await using var host = upstream!;
        IChatStreamViewer viewer;
        try { viewer = await accept(access).ConfigureAwait(false); }
        catch (Exception ex)
        {
            g.Log.Error(ex, $"accepting chat stream {record.Id} failed");
            return;
        }
        await using var viewerScope = viewer;
        var mode = access == GatewayAccess.Interact ? GatewayScopes.Interact : GatewayScopes.Watch;
        g.Log.Write($"attach chat {record.Id} by {who.Subject} from {from} ({mode})");
        g.Audit.Write(Record(g, TermGatewayAudit.Attach, who.Subject, record.Id, mode, from, detail: "chat stream"));
        // The chat owner's dashboard shows the same "being watched" banner a session stream drives (M.ORCH-T935, M.ORCH-T4737).
        var watcher = g.Watchers.Attach(record.Id, who.Subject, access, from);
        try
        {

            using var revoke = new CancellationTokenSource();
            using var stopWatch = new CancellationTokenSource();
            string? revokedWhy = null;
            // As a session's stream (M.ORCH-T1041): the viewer may send a fresh token in band, a "gateway.refreshToken" call with
            // params.token, before its own expires; one the stream's own checks would take extends it (M.ORCH-T4737). Never logged.
            var refusedRefreshes = 0;
            void Refresh(string fresh)
            {
                var p = g.Tokens.Validate(fresh.Trim());
                var refused = credential is null ? "the stream has no token"
                    : p is null ? "bad or expired token"
                    : !string.Equals(p.Subject.Trim(), who.Subject.Trim(), StringComparison.OrdinalIgnoreCase) ? "another member's token"
                    : IsRevokedMember(g, p.Subject) ? "their member key was revoked"
                    : IsRevokedPeer(g, p) ? "its mesh peer key was revoked"
                    : (Shared() ? Access(g, p.Subject, p.Scope, record, requestedMode).Access : GatewayAccess.None) < access ? "less access than the stream has"
                    : null;
                if (refused is not null)
                {
                    if (Interlocked.Increment(ref refusedRefreshes) > MaxRefusedRefreshes) return;
                    g.Log.Write($"token refresh for chat {record.Id} by {who.Subject} refused: {refused}");
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, record.Id, mode, from, detail: "chat stream token refresh refused: " + refused));
                    return;
                }
                if (credential!.Extend(fresh.Trim(), p!))
                    g.Log.Write($"token for chat {record.Id} by {who.Subject} refreshed: good until {p!.ExpiresUtc:HH:mm:ss}Z");
            }
            // As a session's stream: the token, the node and the grant checked again every interval; a check that can't be made
            // MaxWatchFailures times running closes the stream (fails closed).
            var watch = Task.Run(async () =>
            {
                var failures = 0;
                while (!stopWatch.IsCancellationRequested)
                {
                    try { await Task.Delay(g.AuditInterval, stopWatch.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    string? why = null;
                    try
                    {
                        var (current, holder) = credential?.Now ?? ("", who);
                        if (credential is not null && g.Tokens.Validate(current) is null)
                            why = g.Tokens.Expired(holder) ? "token expired" : "revoked: the signing key changed";
                        else if (nodeRefused?.Invoke() is { } gone) why = "revoked: " + gone;
                        else if (IsRevokedMember(g, who.Subject)) why = "revoked: their member key was revoked";
                        else if (credential is not null && IsRevokedPeer(g, holder)) why = "revoked: its mesh peer key was revoked";
                        else
                        {
                            var now = Shared() ? Access(g, who.Subject, holder.Scope, record, requestedMode).Access : GatewayAccess.None;
                            if (now < access) why = $"dropped to {now}";
                        }
                        failures = 0;
                    }
                    catch (Exception ex)
                    {
                        g.Log.Error(ex, "checking a chat stream's access failed; contained");
                        if (++failures >= MaxWatchFailures) why = $"couldn't be checked {failures} times running";
                    }
                    if (why is null) continue;
                    revokedWhy = why;
                    g.Log.Write($"access to chat {record.Id} by {who.Subject} {why}; closing the stream");
                    try { await revoke.CancelAsync().ConfigureAwait(false); }
                    catch (Exception ex) { g.Log.Error(ex, "closing a revoked chat stream failed; contained"); }
                    return;
                }
            });

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, revoke.Token);
            long up = 0, down = 0, refused = 0;
            var fromViewer = Task.Run(async () =>
            {
                while (await viewer.ReceiveAsync(stop.Token).ConfigureAwait(false) is { } text)
                {
                    JsonObject? frame;
                    try { frame = JsonNode.Parse(text) as JsonObject; }
                    catch (JsonException) { frame = null; }
                    if (frame?["method"] is JsonValue m && m.TryGetValue<string>(out var name) && name == ChatRefreshMethod)
                    {
                        try { Refresh(frame["params"]?["token"] is JsonValue tv && tv.TryGetValue<string>(out var fresh) ? fresh : ""); }
                        catch (Exception ex) { g.Log.Error(ex, "refreshing a chat stream's token failed; contained"); }
                        continue;
                    }
                    if (ChatFrameAllowed(frame, record.Id, access, out var method))
                    {
                        await host.SendAsync(text, stop.Token).ConfigureAwait(false);
                        up++;
                        g.Audit.Write(Record(g, TermGatewayAudit.Input, who.Subject, record.Id, mode, from, 1, Encoding.UTF8.GetByteCount(text), detail: method));
                        continue;
                    }
                    if (++refused <= MaxAuditedChatRefusals)
                        g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, record.Id, mode, from,
                            detail: "chat stream frame forbidden: " + (method.Length == 0 ? "no chat method" : TermProtocol.Sanitize(method.Length > 64 ? method[..64] : method))));
                    var callId = frame?["id"] is JsonValue v && (v.TryGetValue<string>(out var _) || v.TryGetValue<long>(out var _)) ? v.DeepClone() : null;
                    await viewer.SendAsync(new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = callId,
                        ["error"] = new JsonObject { ["code"] = ChatForbidden, ["message"] = "Forbidden" },
                    }.ToJsonString(), stop.Token).ConfigureAwait(false);
                }
            });
            var fromHost = Task.Run(async () =>
            {
                while (await host.ReceiveAsync(stop.Token).ConfigureAwait(false) is { } text)
                {
                    if (NamesOtherChat(text, record.Id)) continue;
                    await viewer.SendAsync(text, stop.Token).ConfigureAwait(false);
                    down++;
                }
            });
            var first = await Task.WhenAny(fromViewer, fromHost).ConfigureAwait(false);
            var ended = revokedWhy ?? (first == fromViewer ? "the viewer" : "ChatHost");
            await stop.CancelAsync().ConfigureAwait(false);
            await stopWatch.CancelAsync().ConfigureAwait(false);
            foreach (var task in new[] { fromViewer, fromHost, watch })
            {
                try { await task.ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException) { }
                catch (Exception ex) { g.Log.Error(ex, $"chat stream {record.Id} failed; contained"); }
            }
            try { await viewer.CloseAsync(revokedWhy).ConfigureAwait(false); }
            catch (Exception ex) { g.Log.Error(ex, "closing a chat stream failed; contained"); }
            g.Log.Write($"detach chat {record.Id} by {who.Subject}: ended by {ended}, {up} frames up, {down} down, {refused} refused");
            g.Audit.Write(Record(g, TermGatewayAudit.Detach, who.Subject, record.Id, mode, from, up,
                detail: $"chat stream ended by {ended}; {down} frames down, {refused} refused"));
        }
        finally { g.Watchers.Detach(watcher); }
    }

    /// <summary>The in-band call a chat stream's viewer sends a fresh token with (M.ORCH-T4737); the Gateway answers it itself, and it
    /// never reaches ChatHost.</summary>
    internal const string ChatRefreshMethod = "gateway.refreshToken";

    /// <summary>Whether a viewer's frame may go to ChatHost: a <c>chat.*</c> call on <paramref name="chatId"/> whose method
    /// <paramref name="access"/> allows. <paramref name="method"/> is its method, or empty when it names none.</summary>
    internal static bool ChatFrameAllowed(JsonObject? frame, string chatId, GatewayAccess access, out string method)
    {
        method = frame?["method"] is JsonValue m && m.TryGetValue<string>(out var named) ? named : "";
        if (!ChatSessionChannel.IsChatMethod(method)) return false;
        if (frame!["params"] is not JsonObject p || p["chatId"] is not JsonValue c || !c.TryGetValue<string>(out var on)
            || !string.Equals(on, chatId, StringComparison.Ordinal)) return false;
        return access >= GatewayAccess.Watch && ChatWatchMethods.Contains(method)
            || access >= GatewayAccess.Interact && ChatInteractMethods.Contains(method);
    }

    /// <summary>Whether a ChatHost frame is about a chat other than <paramref name="chatId"/>; such a frame isn't passed on.</summary>
    private static bool NamesOtherChat(string text, string chatId)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject frame && frame["params"] is JsonObject p && p["chatId"] is JsonValue c
                && (!c.TryGetValue<string>(out var on) || !string.Equals(on, chatId, StringComparison.Ordinal));
        }
        catch (JsonException) { return false; }
    }

    /// <summary>A chat stream's viewer on a WebSocket; a frame over <see cref="MaxChatFrame"/> bytes ends it.</summary>
    internal sealed class WebSocketChatViewer(WebSocket socket) : IChatStreamViewer
    {
        private readonly SemaphoreSlim sending = new(1, 1);

        public async Task SendAsync(string text, CancellationToken cancel)
        {
            await sending.WaitAsync(cancel).ConfigureAwait(false);
            try { await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancel).ConfigureAwait(false); }
            finally { sending.Release(); }
        }

        public async Task<string?> ReceiveAsync(CancellationToken cancel)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                WebSocketReceiveResult result;
                try { result = await socket.ReceiveAsync(buffer, cancel).ConfigureAwait(false); }
                catch (WebSocketException) { return null; }
                if (result.MessageType == WebSocketMessageType.Close) return null;
                if (message.Length + result.Count > MaxChatFrame) return null;
                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage) return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }

        public async Task CloseAsync(string? revoked)
        {
            if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                await socket.CloseOutputAsync(revoked is null ? WebSocketCloseStatus.NormalClosure : WebSocketCloseStatus.PolicyViolation,
                    revoked is null ? "" : "access revoked", timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        }

        public ValueTask DisposeAsync()
        {
            socket.Dispose();
            sending.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
