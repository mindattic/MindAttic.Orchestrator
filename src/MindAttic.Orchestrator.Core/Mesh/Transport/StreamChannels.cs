using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Sessions;

namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>
/// A term-stream or chat-session channel as its server sees it (M.ORCH-T3705): the registry accepted the kind from the link's
/// peer, and the handler now decides with the same ACL as the HTTP route (the peer's NodeId in place of a token) and answers once,
/// as a <see cref="ChannelAnswer"/> message, before anything else crosses. A refusal ends the channel.
/// </summary>
public sealed class ChannelAdmission
{
    private readonly int maxMessage;
    private int answered;

    internal ChannelAdmission(PeerChannel channel, int maxMessage)
    {
        Channel = channel;
        this.maxMessage = maxMessage;
    }

    public PeerChannel Channel { get; }
    public string PeerNodeId => Channel.PeerNodeId;

    public async Task RefuseAsync(string reason, CancellationToken cancel = default)
    {
        if (Interlocked.Exchange(ref answered, 1) != 0) throw new InvalidOperationException("the channel was already answered");
        await ChannelFraming.WriteJsonAsync(Channel.Stream, new ChannelAnswer(false, reason), maxMessage, cancel);
    }

    internal async Task AcceptAsync(CancellationToken cancel)
    {
        if (Interlocked.Exchange(ref answered, 1) != 0) throw new InvalidOperationException("the channel was already answered");
        await ChannelFraming.WriteJsonAsync(Channel.Stream, new ChannelAnswer(true), maxMessage, cancel);
    }

    /// <summary>The handler's answer on the opener's side, within the registry's open timeout; throws
    /// <see cref="StreamRefusedException"/> for a refusal.</summary>
    internal static async Task ReadAnswerAsync(PeerChannel channel, ChannelOptions options, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(options.OpenTimeout);
        ChannelAnswer answer;
        try { answer = await ChannelFraming.ReadJsonAsync<ChannelAnswer>(channel.Stream, options.MaxMessage, timeout.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new ChannelRefusedException(channel.Kind.Name, $"no answer within {options.OpenTimeout.TotalSeconds:0} s");
        }
        if (!answer.Ok) throw new StreamRefusedException(channel.Kind.Name, answer.Reason ?? "refused");
    }
}

/// <summary>The peer's handler refused the stream (its ACL: no such session, not shared, no grant): unlike a
/// <see cref="ChannelRefusedException"/>, the other path would refuse it too, so nobody falls back on it.</summary>
public sealed class StreamRefusedException(string kind, string reason) : Exception($"the peer refused the {kind} stream: {reason}")
{
    public string Kind { get; } = kind;
    public string Reason { get; } = reason;
}

/// <summary>One term-stream channel's request: the session and whether the peer only watches.</summary>
public sealed record TermStreamRequest(ChannelAdmission Admission, string SessionId, bool Watch)
{
    public string PeerNodeId => Admission.PeerNodeId;

    public Task RefuseAsync(string reason, CancellationToken cancel = default) => Admission.RefuseAsync(reason, cancel);

    /// <summary>Accepts the stream and hands back its WebSocket, the same frames <c>/sessions/{id}/stream</c> carries (RFC 6455 over
    /// the channel's stream, no HTTP upgrade and no keep-alive: the link has its own).</summary>
    public async Task<WebSocket> AcceptAsync(CancellationToken cancel = default)
    {
        await Admission.AcceptAsync(cancel);
        return WebSocket.CreateFromStream(Admission.Channel.Stream,
            new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = Timeout.InfiniteTimeSpan });
    }
}

/// <summary>
/// Terminal relay streams over a peer link's <see cref="ChannelKinds.TermStream"/> channel (M.ORCH-T3705, mesh-transport.md
/// section 9): the open carries <see cref="SessionKey"/> and <see cref="ModeKey"/> (<c>watch</c>, or nothing to ask for what the
/// ACL allows), the server answers once (<see cref="ChannelAdmission"/>), and then the channel's stream carries WebSocket frames,
/// one TermHost frame per binary message both ways, exactly as <c>/sessions/{id}/stream</c> does, so the Gateway's bridge and a
/// <see cref="WebSocketFrameStream"/> run on it unchanged.
/// </summary>
public static class TermStreamChannel
{
    public const string SessionKey = "session", ModeKey = "mode", Watch = "watch";

    public static void Register(ChannelRegistry registry, Func<TermStreamRequest, CancellationToken, Task> serve, Func<string, bool>? allowed = null) =>
        registry.Register(ChannelKinds.TermStream, async (channel, cancel) =>
        {
            var admission = new ChannelAdmission(channel, registry.Options.MaxMessage);
            if (!channel.Meta.TryGetValue(SessionKey, out var session) || string.IsNullOrWhiteSpace(session))
            {
                await admission.RefuseAsync("no session named", cancel);
                return;
            }
            var watch = channel.Meta.TryGetValue(ModeKey, out var mode) && string.Equals(mode, Watch, StringComparison.OrdinalIgnoreCase);
            await serve(new TermStreamRequest(admission, session, watch), cancel);
        }, allowed);

    /// <summary>Attaches to <paramref name="sessionId"/> on the link's peer: a stream of TermHost frames, as
    /// <see cref="GatewayClient.ConnectAsync"/>'s. Throws <see cref="StreamRefusedException"/> when its ACL refuses, and
    /// <see cref="ChannelRefusedException"/> or an I/O error when the channel itself can't be had.</summary>
    public static async Task<Stream> OpenAsync(ChannelRegistry registry, IPeerLink link, string sessionId, bool watch, CancellationToken cancel = default)
    {
        var meta = new Dictionary<string, string> { [SessionKey] = sessionId };
        if (watch) meta[ModeKey] = Watch;
        var channel = await registry.OpenAsync(link, ChannelKinds.TermStream, meta, cancel);
        try
        {
            await ChannelAdmission.ReadAnswerAsync(channel, registry.Options, cancel);
            return new WebSocketFrameStream(WebSocket.CreateFromStream(channel.Stream,
                new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = Timeout.InfiniteTimeSpan }));
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }

    /// <summary>Over the link to <paramref name="peerNodeId"/> when <paramref name="manager"/> holds one that serves term-stream,
    /// else through <paramref name="fallback"/> (the Gateway over the overlay, as before). An ACL refusal is final: the other path
    /// would refuse it too.</summary>
    public static async Task<Stream> ConnectAsync(PeerConnectionManager? manager, string? peerNodeId, string sessionId, bool watch,
        Func<CancellationToken, Task<Stream>> fallback, CancellationToken cancel = default)
    {
        if (manager is not null && !string.IsNullOrEmpty(peerNodeId) && manager.Link(peerNodeId) is { } link)
        {
            try { return await OpenAsync(manager.Channels, link, sessionId, watch, cancel); }
            catch (Exception e) when (e is not StreamRefusedException && !cancel.IsCancellationRequested) { }
        }
        return await fallback(cancel);
    }
}

/// <summary>One chat-session channel's request: the chat it is about.</summary>
public sealed record ChatSessionRequest(ChannelAdmission Admission, string ChatId)
{
    public string PeerNodeId => Admission.PeerNodeId;

    public Task RefuseAsync(string reason, CancellationToken cancel = default) => Admission.RefuseAsync(reason, cancel);

    /// <summary>Accepts the session; its messages then go through <see cref="ChatSessionChannel.SendAsync"/> and
    /// <see cref="ChatSessionChannel.ReceiveAsync"/>.</summary>
    public async Task<PeerChannel> AcceptAsync(CancellationToken cancel = default)
    {
        await Admission.AcceptAsync(cancel);
        return Admission.Channel;
    }
}

/// <summary>
/// The chat-session channel's framing (M.ORCH-T3705, for the Gateway's chat relay, M.ORCH-T3711): the open carries
/// <see cref="ChatKey"/>, the server answers once (<see cref="ChannelAdmission"/>, the same ACL and sharing as <c>/sessions</c>),
/// and then each message is one JSON-RPC 2.0 object as UTF-8 JSON (<see cref="ChannelFraming"/>, at most the channel's message
/// size): requests and their responses for the <c>chat.*</c> methods the Gateway's <c>/chats</c> routes proxy to ChatHost, and
/// notifications (no id) for what a chat streams.
/// </summary>
public static class ChatSessionChannel
{
    public const string ChatKey = "chat", MethodPrefix = "chat.";

    public static void Register(ChannelRegistry registry, Func<ChatSessionRequest, CancellationToken, Task> serve, Func<string, bool>? allowed = null) =>
        registry.Register(ChannelKinds.ChatSession, async (channel, cancel) =>
        {
            var admission = new ChannelAdmission(channel, registry.Options.MaxMessage);
            if (!channel.Meta.TryGetValue(ChatKey, out var chat) || string.IsNullOrWhiteSpace(chat))
            {
                await admission.RefuseAsync("no chat named", cancel);
                return;
            }
            await serve(new ChatSessionRequest(admission, chat), cancel);
        }, allowed);

    /// <summary>Opens <paramref name="chatId"/> on the link's peer; throws as <see cref="TermStreamChannel.OpenAsync"/> does.</summary>
    public static async Task<PeerChannel> OpenAsync(ChannelRegistry registry, IPeerLink link, string chatId, CancellationToken cancel = default)
    {
        var channel = await registry.OpenAsync(link, ChannelKinds.ChatSession, new Dictionary<string, string> { [ChatKey] = chatId }, cancel);
        try
        {
            await ChannelAdmission.ReadAnswerAsync(channel, registry.Options, cancel);
            return channel;
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }

    /// <summary>Whether <paramref name="method"/> is one the channel carries.</summary>
    public static bool IsChatMethod(string? method) => method is { Length: > 5 } && method.StartsWith(MethodPrefix, StringComparison.Ordinal);

    public static ValueTask SendAsync(PeerChannel channel, JsonObject message, CancellationToken cancel = default) =>
        channel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), cancel);

    /// <summary>The next message, or null once the peer ended the session; throws <see cref="InvalidDataException"/> for one that
    /// isn't a JSON object.</summary>
    public static async ValueTask<JsonObject?> ReceiveAsync(PeerChannel channel, CancellationToken cancel = default)
    {
        if (await channel.ReceiveAsync(cancel) is not { } bytes) return null;
        try { return JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("a chat-session message is a JSON object"); }
        catch (JsonException e) { throw new InvalidDataException("a chat-session message is a JSON object", e); }
    }
}
