using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Chats;

namespace MindAttic.Orchestrator.Gateway;

internal sealed record ChatStartRequest(
    [property: JsonPropertyName("repo")] string? Repo,
    [property: JsonPropertyName("login")] string? Login,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("permissionMode")] string? PermissionMode,
    [property: JsonPropertyName("title")] string? Title);

internal sealed record ChatStartResponse([property: JsonPropertyName("chatId")] string ChatId);

/// <summary>
/// The Gateway's chat routes over this machine's ChatHost (M.ORCH-T4689, <see cref="GatewayServices.ChatHost"/>): a chat is checked as
/// a session whose id is its chat id (<see cref="ChatRecord"/>), so the sharing and ACL match <c>/sessions</c>, and anything a caller
/// may not see answers 404 like a chat that isn't there. Audited by who and which method, never tokens or chat text.
/// <list type="bullet">
/// <item><c>GET /chats</c>: <c>chat.list</c>, only the chats the caller may see; 503 while ChatHost is down.</item>
/// <item><c>POST /chats</c> <c>{ repo, login, model?, permissionMode?, title? }</c>: <c>chat.create</c> with <c>POST /sessions</c>' rules;
/// <c>bypassPermissions</c> only for the owner or a peer.</item>
/// <item><c>DELETE /chats/{id}</c>: <c>chat.close</c> for whoever <see cref="CanControl"/> allows; anyone else gets 404.</item>
/// </list>
/// </summary>
internal static partial class GatewayApp
{
    private const string ChatHelloClient = "MindAttic.Orchestrator.Gateway";

    private static readonly JsonSerializerOptions ChatJson = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> ChatModes = new(StringComparer.Ordinal)
        { "default", "acceptEdits", "bypassPermissions", "plan", "dontAsk", "auto" };

    /// <summary>A chat as the ACL sees it: a session with the chat's id, login, folder and title, its repo the folder's name.</summary>
    internal static TermSessionRecord ChatRecord(ChatInfo chat) => new()
    {
        Id = chat.ChatId,
        Login = string.IsNullOrEmpty(chat.Login) ? null : chat.Login,
        Repo = Path.GetFileName(chat.Cwd.TrimEnd('\\', '/')),
        Cwd = chat.Cwd,
        Title = chat.Title,
    };

    /// <summary>The access <paramref name="who"/> has to <paramref name="chat"/>: none unless the owner shares it with them, as for a session.</summary>
    internal static GatewayAccess ChatAccess(GatewayServices g, GatewayPrincipal who, ChatInfo chat, string? requestedMode = null)
    {
        var record = ChatRecord(chat);
        return g.Broadcast.Current.IsSharedWith(record.Id, PeerOf(who) is not null)
            ? Access(g, who.Subject, who.Scope, record, requestedMode).Access : GatewayAccess.None;
    }

    private static void MapChats(WebApplication app, GatewayServices g)
    {
        MapChatStream(app, g);

        app.MapGet("/chats", async (HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                if (await ChatListAsync(g, http.RequestAborted).ConfigureAwait(false) is not { } chats)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                return Results.Json(chats.Where(c => ChatAccess(g, who, c) != GatewayAccess.None).ToList(), ChatJson);
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "listing chats failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapPost("/chats", async (ChatStartRequest? request, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, "", RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                var peer = PeerOf(who);
                if (g.Grants.Hub is null && peer is null) return Results.NotFound();
                var from = RemoteOf(http);
                var isOwner = IsOwner(g, who.Subject);
                var by = peer is null ? "" : $"peer {peer}: ";
                IResult Refuse(string why, int status = StatusCodes.Status403Forbidden)
                {
                    g.Log.Write($"chat.create for {who.Subject} {by}from {from} refused: {why}");
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, "", "none", from, detail: $"chat.create: {by}{why}"));
                    return Results.Json(new TicketsResponse(1, $"The host refused it: {why}."), statusCode: status);
                }
                if (!GatewayScopes.CanInteract(who.Scope)) return Refuse("opening a chat needs an interact token");
                if (!isOwner && !g.Grants.IsActiveMember(who.Subject)) return Refuse("only active org members open chats here");
                var repo = request?.Repo?.Trim();
                if (!HubNames.IsRepo(repo)) return Results.BadRequest();
                if (peer is not null && string.IsNullOrWhiteSpace(request!.Login)) return Results.BadRequest();
                var login = TermMemberKeys.Normalize(request!.Login is { Length: > 0 } l ? l : who.Subject);
                if (login.Length is 0 or > 256 || !login.Contains('@', StringComparison.Ordinal)) return Results.BadRequest();
                if (!isOwner && !g.Grants.LoginsOf(who.Subject).Contains(login)) return Refuse("members open chats only on their own logins");
                var mode = string.IsNullOrWhiteSpace(request.PermissionMode) ? null : request.PermissionMode.Trim();
                if (mode is not null && !ChatModes.Contains(mode)) return Results.BadRequest();
                if (mode == "bypassPermissions" && !isOwner && peer is null) return Refuse("only the owner opens a chat that bypasses permissions");
                var model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();
                var title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
                if (model is { Length: > 200 } || title is { Length: > 200 }) return Results.BadRequest();
                if (new MindAttic.Tickets.Workspace(TicketsRunner.WorkspaceRoot).Find(repo!) is not { } found) return Refuse($"no repo named {repo} here", StatusCodes.Status404NotFound);
                var parameters = new JsonObject { ["login"] = login, ["cwd"] = found.Path };
                if (model is not null) parameters["model"] = model;
                if (mode is not null) parameters["permissionMode"] = mode;
                if (title is not null) parameters["title"] = title;
                var (result, error, up) = await ChatCallAsync(g, "chat.create", parameters, http.RequestAborted).ConfigureAwait(false);
                var chatId = result?["chatId"] is JsonValue v && v.TryGetValue<string>(out var id) ? id : null;
                g.Log.Write($"chat.create {repo} on {login} for {who.Subject} {by}from {from}: {(chatId is not null ? chatId : up ? "failed" : "ChatHost is down")}");
                g.Audit.Write(Record(g, TermGatewayAudit.Start, who.Subject, chatId ?? "", GatewayScopes.Interact, from,
                    detail: $"{by}chat.create {repo} on {login}{(mode is null ? "" : $" ({mode})")}: {(chatId is not null ? "opened" : up ? "failed" : "ChatHost is down")}"));
                if (!up) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                if (chatId is null) return Results.Json(new TicketsResponse(1, g.Secrets.MaskText(ChatErrorText(error))), statusCode: StatusCodes.Status502BadGateway);
                return Results.Json(new ChatStartResponse(chatId));
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "opening a chat failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });

        app.MapDelete("/chats/{id}", async (string id, HttpContext http) =>
        {
            try
            {
                if (Authenticate(http, g) is not { } who)
                {
                    AuditRefusal(g, TermProtocol.Sanitize(id), RemoteOf(http), TokenRefusal(http));
                    return Results.Unauthorized();
                }
                var from = RemoteOf(http);
                var by = PeerOf(who) is { } peer ? $"peer {peer}: " : "";
                if (await ChatListAsync(g, http.RequestAborted).ConfigureAwait(false) is not { } chats)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                var chat = chats.FirstOrDefault(c => string.Equals(c.ChatId, id, StringComparison.Ordinal));
                // Only the owner (a peer acts as the owner) or the member whose login it runs on, with an interact token, and only a
                // chat shared with them; anyone else can't tell it's there.
                if (chat is null || ChatAccess(g, who, chat) == GatewayAccess.None || !CanControl(g, who, ChatRecord(chat)))
                {
                    g.Audit.Write(Record(g, TermGatewayAudit.Refused, who.Subject, TermProtocol.Sanitize(id), "none", from,
                        detail: by + (chat is null ? "chat.close: no such chat" : "chat.close: not theirs")));
                    return Results.NotFound();
                }
                var (_, error, up) = await ChatCallAsync(g, "chat.close", new JsonObject { ["chatId"] = chat.ChatId }, http.RequestAborted).ConfigureAwait(false);
                var ok = up && error is null;
                g.Log.Write($"chat.close {chat.ChatId} for {who.Subject} {by}from {from}: {(ok ? "closed" : up ? "failed" : "ChatHost is down")}");
                g.Audit.Write(Record(g, TermGatewayAudit.Stop, who.Subject, chat.ChatId, GatewayScopes.Interact, from,
                    detail: by + "chat.close: " + (ok ? "closed" : up ? "failed" : "ChatHost is down")));
                if (!up) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                return ok ? Results.Ok() : Results.NotFound();
            }
            catch (Exception ex)
            {
                g.Log.Error(ex, "closing a chat failed; contained");
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
        });
    }

    /// <summary>ChatHost's <c>chat.list</c>, or null while ChatHost is down or answers with an error.</summary>
    private static async Task<List<ChatInfo>?> ChatListAsync(GatewayServices g, CancellationToken cancel)
    {
        var (result, error, up) = await ChatCallAsync(g, "chat.list", new JsonObject(), cancel).ConfigureAwait(false);
        return !up || error is not null ? null : result.Deserialize<List<ChatInfo>>(ChatJson) ?? [];
    }

    /// <summary>
    /// One call on its own ChatHost connection, after a <c>session.hello</c> with no role and the events capability: the result, or
    /// the error ChatHost answered; <c>Up</c> false when ChatHost couldn't be reached or refused the hello. Its token is never logged.
    /// </summary>
    private static async Task<(JsonNode? Result, JsonObject? Error, bool Up)> ChatCallAsync(GatewayServices g, string method, JsonObject parameters,
        CancellationToken cancel)
    {
        IChatHostChannel channel;
        string token;
        try { (channel, token) = await g.ChatHost.ConnectAsync(cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            g.Log.Write($"ChatHost isn't reachable for {method}: {ex.GetType().Name}");
            return (null, null, false);
        }
        await using var _ = channel;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        if (await ChatHelloAsync(channel, token, timeout.Token).ConfigureAwait(false) is not null) return (null, null, false);
        var answer = await ChatAnswerAsync(channel, 2, method, parameters, timeout.Token).ConfigureAwait(false);
        return answer is null ? (null, null, false) : (answer["result"], answer["error"] as JsonObject, true);
    }

    /// <summary>Says <c>session.hello</c> on <paramref name="channel"/>; null once ChatHost accepted it, else why not.</summary>
    internal static async Task<string?> ChatHelloAsync(IChatHostChannel channel, string token, CancellationToken cancel)
    {
        var answer = await ChatAnswerAsync(channel, 1, "session.hello", new JsonObject
        {
            ["token"] = token,
            ["protocolVersion"] = 1,
            ["client"] = ChatHelloClient,
            ["clientVersion"] = Version,
            ["capabilities"] = new JsonArray("events"),
        }, cancel).ConfigureAwait(false);
        return answer is null ? "ChatHost closed the connection" : answer["error"] is JsonObject ? "ChatHost refused the hello" : null;
    }

    /// <summary>Sends one call and reads until its answer, skipping notifications; null when the connection closed first.</summary>
    private static async Task<JsonObject?> ChatAnswerAsync(IChatHostChannel channel, long id, string method, JsonObject parameters, CancellationToken cancel)
    {
        await channel.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString(), cancel)
            .ConfigureAwait(false);
        while (await channel.ReceiveAsync(cancel).ConfigureAwait(false) is { } text)
        {
            JsonObject? frame;
            try { frame = JsonNode.Parse(text) as JsonObject; }
            catch (JsonException) { continue; }
            if (frame?["id"] is JsonValue v && v.TryGetValue<long>(out var got) && got == id) return frame;
        }
        return null;
    }

    private static string ChatErrorText(JsonObject? error) =>
        error?["message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : "ChatHost opened no chat.";
}
