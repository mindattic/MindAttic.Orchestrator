using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>
/// One page's Bridge to UiHost's socket, relayed by its .NET host (M.ORCH-T4586): the port of the Tauri app's
/// <c>src-tauri/src/relay.rs</c>, for the WebView2 hosts. The page opens a connection and gets the host's frames through the
/// delegates it gives; this class holds the loopback WebSocket and sets the token on the page's <c>session.hello</c> on the
/// way out, so the page never gets the token, the port or the socket's address. It references no UI: each host passes the
/// page's calls in and the page's delegates. One connection per page; opening again replaces it.
/// </summary>
public sealed class BridgeRelay : IDisposable
{
    /// <summary>The largest frame the page may send (the kit's <c>DEFAULT_MAX_FRAME_BYTES</c>); a larger one closes with 1009.</summary>
    public const int MaxFrameBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Frames handed to the page that it has not acknowledged; past it the relay stops reading the socket, so a page that
    /// stopped reading backs up into UiHost, which answers a client too far behind with a snapshot.
    /// </summary>
    public const long UnreadFrames = 1024;

    public const string NotRunning = "UiHost is not running yet.";
    public const string NotOpened = "The connection to UiHost could not be opened.";
    public const string ChatNotOpened = "The connection to ChatHost could not be opened.";

    private readonly Func<CancellationToken, Task<RelayHost.Live>> _target;
    private readonly string _notOpened;
    private readonly object _gate = new();
    private int _next;
    private Connection? _open;

    /// <summary>The page's Bridge to UiHost.</summary>
    public BridgeRelay(RelayHost host)
    {
        _target = async cancel => await host.RefreshAsync(cancel).ConfigureAwait(false) ?? throw new RelayException(NotRunning);
        _notOpened = NotOpened;
    }

    /// <summary>The page's chat connection to ChatHost (M.ORCH-T4718), Electron's <c>backends.chat</c>: the same relay, its token on the hello.</summary>
    public BridgeRelay(ChatHostFinder chat)
    {
        _target = chat.FindOrStartAsync;
        _notOpened = ChatNotOpened;
    }

    /// <summary>
    /// Opens the page's connection to the host the discovery files name now and answers its id. The host's text frames go
    /// to <paramref name="onText"/>, the end of the connection, once, to <paramref name="onClosed"/> with its code and reason;
    /// both are called on a background thread, in order. Throws <see cref="RelayException"/> when it can't open.
    /// </summary>
    public async Task<int> OpenAsync(Action<string> onText, Action<int, string> onClosed, CancellationToken cancel = default)
    {
        var live = await _target(cancel).ConfigureAwait(false);
        var socket = await Relay.ConnectAsync(live.Endpoint.SocketUri, cancel).ConfigureAwait(false) ?? throw new RelayException(_notOpened);
        var connection = new Connection(Interlocked.Increment(ref _next), socket, live.Token, onText, onClosed);
        Connection? replaced;
        lock (_gate)
        {
            replaced = _open;
            _open = connection;
        }
        replaced?.Drop();
        connection.Start();
        return connection.Id;
    }

    /// <summary>A frame from the page, sent in the order the page sent it.</summary>
    public void Send(int id, string text) => Find(id)?.Queue(new RelayOut.Text(text));

    /// <summary>The page closes the connection; the end comes to its <c>onClosed</c> when UiHost answers.</summary>
    public void Close(int id, int? code = null, string? reason = null) =>
        Find(id)?.Queue(new RelayOut.Close(ClientCloseCode(code ?? Relay.CloseNormal), Relay.Reason(reason ?? "renderer closed", 120)));

    /// <summary>The page says how many of this connection's frames it has taken so far.</summary>
    public void Ack(int id, long count) => Find(id)?.Ack(count);

    /// <summary>Ends the page's connection without telling it, when its window is gone or its page loads again.</summary>
    public void Drop()
    {
        Connection? open;
        lock (_gate)
        {
            open = _open;
            _open = null;
        }
        open?.Drop();
    }

    public void Dispose() => Drop();

    /// <summary>
    /// Sets <c>params.token</c> on a <c>session.hello</c> frame, replacing any the page put there. Any other frame, or text that
    /// is not JSON, comes back unchanged.
    /// </summary>
    internal static string WithHelloToken(string text, string token)
    {
        if (!text.Contains("session.hello", StringComparison.Ordinal)) return text;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject message
                || message["method"] is not JsonValue method || !method.TryGetValue<string>(out var name) || name != "session.hello"
                || message["params"] is not JsonObject parameters)
                return text;
            parameters["token"] = token;
            return message.ToJsonString();
        }
        catch (JsonException)
        {
            return text;
        }
    }

    /// <summary>A WebSocket client may close with 1000 or 3000 to 4999 only.</summary>
    internal static int ClientCloseCode(int code) => code == Relay.CloseNormal || code is >= 3000 and <= 4999 ? code : Relay.CloseNormal;

    private Connection? Find(int id)
    {
        lock (_gate) return _open is { } open && open.Id == id ? open : null;
    }

    private sealed class Connection(int id, ClientWebSocket socket, string token, Action<string> onText, Action<int, string> onClosed)
        : RelayConnection(id, socket, onClosed)
    {
        protected override long Unread => UnreadFrames;
        protected override int MaxSendBytes => MaxFrameBytes;
        protected override string TooBigReason => "frame too big";
        protected override bool EndsOnClose => false;

        protected override string Outgoing(string text) => WithHelloToken(text, token);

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
