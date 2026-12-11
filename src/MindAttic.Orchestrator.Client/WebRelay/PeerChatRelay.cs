using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>
/// One page's peer-chat streams to UiHost's <c>/peer-chat</c>, relayed by its .NET host (M.ORCH-T4788): peerChatWire.ts's
/// <c>PEER_CHAT_STREAM</c> for the WebView2 hosts, as Electron's Main relays it. The page opens a stream with <c>{ machine, chatId }</c>;
/// this class opens the loopback WebSocket, sends the first frame <c>{ token, machine, chatId }</c> itself, then relays the chat's
/// JSON-RPC text frames both ways untouched. A refusal (4404 for a chat the mesh can't reach) is the stream's close. The page never
/// gets the token, the port or the socket's address. Nothing but the machine and chat id is ever logged by a caller.
/// </summary>
public sealed class PeerChatRelay(RelayHost host) : IDisposable
{
    /// <summary>peerChatWire.ts's <c>PEER_CHAT_STREAM</c>.</summary>
    public const string StreamName = "peer-chat";

    /// <summary>UiHost's peer-chat socket path.</summary>
    public const string Path = "/peer-chat";

    /// <summary>The longest machine name or chat id, as peerChatWire.ts's <c>MAX_NAME</c>.</summary>
    public const int MaxName = 128;

    /// <summary>The largest frame the page may send; a larger one closes with 1009.</summary>
    public const int MaxFrameBytes = BridgeRelay.MaxFrameBytes;

    /// <summary>Frames handed to the page that it has not acknowledged; past it the relay stops reading the socket.</summary>
    public const long UnreadFrames = BridgeRelay.UnreadFrames;

    public const string NotRunning = "UiHost is not running yet.";
    public const string NotOpened = "The peer chat stream could not be opened.";
    public const string BadParams = "A peer chat stream needs a machine and a chatId.";

    private readonly object _gate = new();
    private readonly Dictionary<int, Connection> _open = [];
    private int _next;

    /// <summary>
    /// Opens the peer chat <c>{ machine, chatId }</c> and answers its id. The chat's text frames go to <paramref name="onText"/>, the
    /// end, once, to <paramref name="onClosed"/> with its code and reason; both on a background thread, in order. Throws
    /// <see cref="RelayException"/> when it can't open.
    /// </summary>
    public async Task<int> OpenAsync(JsonElement parameters, Action<string> onText, Action<int, string> onClosed, CancellationToken cancel = default)
    {
        if (!Names(parameters, out var machine, out var chatId)) throw new RelayException(BadParams);
        var live = await host.RefreshAsync(cancel).ConfigureAwait(false) ?? throw new RelayException(NotRunning);
        var socket = await Relay.ConnectAsync(new Uri($"ws://127.0.0.1:{live.Endpoint.Port}{Path}"), cancel).ConfigureAwait(false)
            ?? throw new RelayException(NotOpened);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Relay.ConnectTimeout);
            await socket.SendAsync(Encoding.UTF8.GetBytes(FirstFrame(live.Token, machine, chatId)), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            socket.Dispose();
            cancel.ThrowIfCancellationRequested();
            throw new RelayException(NotOpened);
        }

        var connection = new Connection(this, Interlocked.Increment(ref _next), socket, onText, onClosed);
        lock (_gate) _open[connection.Id] = connection;
        connection.Start();
        return connection.Id;
    }

    /// <summary>A frame from the page for the stream <paramref name="id"/>, sent in the order the page sent it.</summary>
    public void Send(int id, string text) => Find(id)?.Queue(new RelayOut.Text(text));

    /// <summary>Closes the stream; the chat goes on.</summary>
    public void Close(int id) => Find(id)?.Queue(new RelayOut.Close(Relay.CloseNormal, ""));

    /// <summary>The page says how many of this stream's frames it has taken so far.</summary>
    public void Ack(int id, long count) => Find(id)?.Ack(count);

    /// <summary>Ends the page's streams without telling it, when its window is gone or its page loads again.</summary>
    public void Drop()
    {
        Connection[] open;
        lock (_gate)
        {
            open = [.. _open.Values];
            _open.Clear();
        }
        foreach (var connection in open) connection.Drop();
    }

    public void Dispose() => Drop();

    /// <summary><c>/peer-chat</c>'s first frame, <c>{ token, machine, chatId }</c>.</summary>
    internal static string FirstFrame(string token, string machine, string chatId) =>
        new JsonObject { ["token"] = token, ["machine"] = machine, ["chatId"] = chatId }.ToJsonString();

    /// <summary>peerChatWire.ts's <c>readPeerChatParams</c>: two non-empty strings of at most <see cref="MaxName"/> UTF-16 units.</summary>
    internal static bool Names(JsonElement parameters, out string machine, out string chatId)
    {
        machine = chatId = "";
        if (parameters.ValueKind != JsonValueKind.Object) return false;
        if (Name(parameters, "machine") is not { } m || Name(parameters, "chatId") is not { } c) return false;
        machine = m;
        chatId = c;
        return true;
    }

    private static string? Name(JsonElement parameters, string name) =>
        parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 and <= MaxName } text ? text : null;

    private Connection? Find(int id)
    {
        lock (_gate) return _open.GetValueOrDefault(id);
    }

    private void Remove(int id)
    {
        lock (_gate) _open.Remove(id);
    }

    private sealed class Connection(PeerChatRelay relay, int id, ClientWebSocket socket, Action<string> onText, Action<int, string> onClosed)
        : RelayConnection(id, socket, (code, reason) =>
        {
            relay.Remove(id);
            onClosed(code, reason);
        })
    {
        protected override long Unread => UnreadFrames;
        protected override int MaxSendBytes => MaxFrameBytes;
        protected override string TooBigReason => "frame too big";
        protected override bool EndsOnClose => true;

        protected override async Task ReadAsync()
        {
            var frame = new ArrayBufferWriter<byte>();
            for (;;)
            {
                await WaitForRoomAsync().ConfigureAwait(false);
                ValueWebSocketReceiveResult read;
                do
                {
                    read = await Socket.ReceiveAsync(frame.GetMemory(16 * 1024), Stopping).ConfigureAwait(false);
                    frame.Advance(read.Count);
                }
                while (!read.EndOfMessage && read.MessageType != WebSocketMessageType.Close);

                if (read.MessageType == WebSocketMessageType.Close)
                {
                    await HostClosedAsync().ConfigureAwait(false);
                    return;
                }
                if (read.MessageType == WebSocketMessageType.Text)
                {
                    Delivered++;
                    var text = Encoding.UTF8.GetString(frame.WrittenSpan);
                    if (!Deliver(() => onText(text))) return;
                }
                frame.ResetWrittenCount();
            }
        }
    }
}
