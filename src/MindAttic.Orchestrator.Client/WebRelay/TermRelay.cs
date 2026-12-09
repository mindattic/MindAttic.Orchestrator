using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Client.Term;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>
/// One page's terminal streams to UiHost's <c>/term</c>, relayed by its .NET host (M.ORCH-T4586): the port of the Tauri app's
/// <c>src-tauri/src/term.rs</c>, for the WebView2 hosts. The page opens a stream; this class opens the loopback WebSocket,
/// sends the first frame with the token itself, then relays the socket's messages both ways unchanged (protocol.md section 6):
/// output reaches the page as raw bytes, the messages already waiting joined into one; keys and paste come back as bytes and a
/// resize as text. A refusal (4400, 4401, 4404, 4408) is the stream's close. The page never gets the token, the port or the
/// socket's address. It references no UI: each host passes the page's calls in and the page's delegates.
/// </summary>
public sealed class TermRelay(RelayHost host) : IDisposable
{
    /// <summary>termWire.ts's <c>TERM_STREAM</c>: the one stream name.</summary>
    public const string StreamName = "term";

    /// <summary>Output messages already waiting on the socket are joined into one for the page, up to this many bytes.</summary>
    public const int BatchBytes = 256 * 1024;

    /// <summary>Bytes handed to the page that it has not acknowledged; past it the relay stops reading the socket.</summary>
    public const long UnreadBytes = 4 * 1024 * 1024;

    public const string NotRunning = "UiHost is not running yet.";
    public const string NotOpened = "The terminal stream could not be opened.";
    public const string UnknownStream = "No stream has that name.";
    public const string BadParams = "A terminal stream needs a sessionId, cols and rows.";

    private readonly object _gate = new();
    private readonly Dictionary<int, Connection> _open = [];
    private int _next;

    /// <summary>
    /// Opens the stream <paramref name="name"/> with the page's <c>{ sessionId, cols, rows }</c> and answers its id. Output goes
    /// to <paramref name="onOutput"/> (the memory is reused: copy what is kept past the call), the host's text messages to
    /// <paramref name="onText"/> and the end, once, to <paramref name="onClosed"/> with its code and reason; all on a background
    /// thread, in order. Throws <see cref="RelayException"/> when it can't open.
    /// </summary>
    public async Task<int> OpenAsync(string name, JsonElement parameters, Action<ReadOnlyMemory<byte>> onOutput, Action<string> onText,
        Action<int, string> onClosed, CancellationToken cancel = default)
    {
        if (name != StreamName) throw new RelayException(UnknownStream);
        var live = await host.RefreshAsync(cancel).ConfigureAwait(false) ?? throw new RelayException(NotRunning);
        var first = FirstFrame(live.Token, parameters) ?? throw new RelayException(BadParams);
        var socket = await Relay.ConnectAsync(new Uri($"ws://127.0.0.1:{live.Endpoint.Port}{TermStream.Path}"), cancel).ConfigureAwait(false)
            ?? throw new RelayException(NotOpened);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Relay.ConnectTimeout);
            await socket.SendAsync(Encoding.UTF8.GetBytes(first), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            socket.Dispose();
            cancel.ThrowIfCancellationRequested();
            throw new RelayException(NotOpened);
        }

        var connection = new Connection(this, Interlocked.Increment(ref _next), socket, onOutput, onText, onClosed);
        lock (_gate) _open[connection.Id] = connection;
        connection.Start();
        return connection.Id;
    }

    /// <summary>A text message from the page (a resize) for the stream <paramref name="id"/>.</summary>
    public void Send(int id, string text) => Find(id)?.Queue(new RelayOut.Text(text));

    /// <summary>Input bytes from the page (keys or paste) for the stream <paramref name="id"/>.</summary>
    public void Input(int id, ReadOnlySpan<byte> bytes) => Find(id)?.Queue(new RelayOut.Binary(bytes.ToArray()));

    /// <summary>Closes the stream; the session and its CLI go on.</summary>
    public void Close(int id) => Find(id)?.Queue(new RelayOut.Close(Relay.CloseNormal, ""));

    /// <summary>The page says how many of this stream's bytes it has taken so far.</summary>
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

    /// <summary><c>/term</c>'s first frame, <c>{ token, sessionId, cols, rows }</c>; null for what termWire.ts's <c>readTermParams</c> refuses.</summary>
    internal static string? FirstFrame(string token, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("sessionId", out var session) || session.ValueKind != JsonValueKind.String)
            return null;
        // A string's length is its UTF-16 units, as JavaScript counts them.
        var sessionId = session.GetString()!;
        if (sessionId.Length is 0 or > TermStream.MaxSessionIdLength) return null;
        if (Size(parameters, "cols") is not { } cols || Size(parameters, "rows") is not { } rows) return null;
        return new JsonObject { ["token"] = token, ["sessionId"] = sessionId, ["cols"] = cols, ["rows"] = rows }.ToJsonString();
    }

    /// <summary>termWire.ts's <c>isSize</c>: a whole number from 1 to 4096, 80.0 included.</summary>
    private static int? Size(JsonElement parameters, string name) =>
        parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            && number == Math.Floor(number) && number is > 0 and <= TermStream.MaxSize
            ? (int)number : null;

    private Connection? Find(int id)
    {
        lock (_gate) return _open.GetValueOrDefault(id);
    }

    private void Remove(int id)
    {
        lock (_gate) _open.Remove(id);
    }

    private sealed class Connection(TermRelay relay, int id, ClientWebSocket socket, Action<ReadOnlyMemory<byte>> onOutput,
        Action<string> onText, Action<int, string> onClosed)
        : RelayConnection(id, socket, (code, reason) =>
        {
            relay.Remove(id);
            onClosed(code, reason);
        })
    {
        protected override long Unread => UnreadBytes;
        protected override int MaxSendBytes => TermStream.MaxMessageBytes;
        protected override string TooBigReason => "message too big";
        protected override bool EndsOnClose => true;

        protected override async Task ReadAsync()
        {
            var buffer = new byte[TermStream.MaxMessageBytes];
            var batch = new ArrayBufferWriter<byte>();
            var text = new ArrayBufferWriter<byte>();
            // A message read while joining output that was not output: it is handled next, in its place, from the buffer.
            ValueWebSocketReceiveResult? held = null;
            // A read started while joining output that had nothing waiting yet; it is the next one awaited.
            Task<ValueWebSocketReceiveResult>? pending = null;
            for (;;)
            {
                ValueWebSocketReceiveResult read;
                if (held is { } waiting)
                {
                    read = waiting;
                    held = null;
                }
                else
                {
                    await WaitForRoomAsync().ConfigureAwait(false);
                    read = pending is not null ? await pending.ConfigureAwait(false) : await Socket.ReceiveAsync(buffer.AsMemory(), Stopping).ConfigureAwait(false);
                    pending = null;
                }

                switch (read.MessageType)
                {
                    case WebSocketMessageType.Close:
                        await HostClosedAsync().ConfigureAwait(false);
                        return;

                    case WebSocketMessageType.Binary:
                        batch.Write(buffer.AsSpan(0, read.Count));
                        var end = read.EndOfMessage;
                        while (!end || batch.WrittenCount < BatchBytes)
                        {
                            if (!end)
                            {
                                var rest = await Socket.ReceiveAsync(buffer.AsMemory(), Stopping).ConfigureAwait(false);
                                if (rest.MessageType == WebSocketMessageType.Close) { held = rest; break; }
                                batch.Write(buffer.AsSpan(0, rest.Count));
                                end = rest.EndOfMessage;
                                continue;
                            }
                            var next = Socket.ReceiveAsync(buffer.AsMemory(), Stopping);
                            if (!next.IsCompleted)
                            {
                                pending = next.AsTask();
                                break;
                            }
                            var more = next.Result;
                            if (more.MessageType != WebSocketMessageType.Binary)
                            {
                                held = more;
                                break;
                            }
                            batch.Write(buffer.AsSpan(0, more.Count));
                            end = more.EndOfMessage;
                        }
                        Delivered += batch.WrittenCount;
                        var ok = Deliver(() => onOutput(batch.WrittenMemory));
                        batch.ResetWrittenCount();
                        if (!ok) return;
                        break;

                    case WebSocketMessageType.Text:
                        text.Write(buffer.AsSpan(0, read.Count));
                        while (!read.EndOfMessage)
                        {
                            read = await Socket.ReceiveAsync(buffer.AsMemory(), Stopping).ConfigureAwait(false);
                            if (read.MessageType == WebSocketMessageType.Close)
                            {
                                await HostClosedAsync().ConfigureAwait(false);
                                return;
                            }
                            text.Write(buffer.AsSpan(0, read.Count));
                        }
                        Delivered += text.WrittenCount;
                        var message = Encoding.UTF8.GetString(text.WrittenSpan);
                        text.ResetWrittenCount();
                        if (!Deliver(() => onText(message))) return;
                        break;
                }
            }
        }
    }
}
