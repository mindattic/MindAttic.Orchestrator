using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace MindAttic.Orchestrator.Client.Term;

/// <summary>How a terminal stream closes: UiHost's refusals (docs/electron/protocol.md section 6) and a frontend's own.</summary>
public static class TermCloseCode
{
    public const int Normal = 1000;
    /// <summary>The socket was lost without a close frame.</summary>
    public const int Abnormal = 1006;
    /// <summary>A message larger than <see cref="TermStream.MaxMessageBytes"/>.</summary>
    public const int TooBig = 1009;
    /// <summary>A frontend's own: UiHost is not connected.</summary>
    public const int BackendDown = 1013;
    /// <summary>The first frame was not <c>{ token, sessionId, cols, rows }</c>.</summary>
    public const int BadHello = 4400;
    public const int BadToken = 4401;
    /// <summary>No live host serves the session.</summary>
    public const int NotFound = 4404;
    public const int HelloTimeout = 4408;
}

/// <summary>
/// One terminal session's stream over UiHost's <c>/term</c> (M.ORCH-T4362, docs/electron/protocol.md section 6), as
/// Electron's <c>src/shared/termWire.ts</c> has it. <see cref="Hosting.HostConnection.OpenTermAsync"/> makes it on a socket
/// whose first frame, the one carrying the token, is already sent, so no token passes through here. Subscribe, then
/// <see cref="Start"/>. The events are raised on the reading thread, in the order the host sent them.
/// </summary>
public sealed class TermStream : IAsyncDisposable
{
    /// <summary>UiHost's terminal socket path.</summary>
    public const string Path = "/term";

    /// <summary>The largest message either way; a larger one from here closes the socket with 1009.</summary>
    public const int MaxMessageBytes = 64 * 1024;

    /// <summary>The longest session id and the largest column or row count the host takes.</summary>
    public const int MaxSessionIdLength = 200;
    public const int MaxSize = 4096;

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Task? _read;
    private int _closed;

    internal TermStream(WebSocket socket) => _socket = socket;

    /// <summary>Output bytes (raw VT). The memory is reused: copy what is kept past the handler.</summary>
    public event Action<ReadOnlyMemory<byte>>? Output;

    /// <summary>The session's size, and whether this stream owns it; null when the host didn't say (the replay's size).</summary>
    public event Action<int, int, bool?>? Resized;

    /// <summary>The CLI exited with this code.</summary>
    public event Action<int>? Exited;

    /// <summary>The stream ended, once: a <see cref="TermCloseCode"/> and the reason given. Nothing is raised after it.</summary>
    public event Action<int, string>? Closed;

    /// <summary>True when <paramref name="value"/> is a column or row count the host takes.</summary>
    public static bool IsSize(int value) => value is > 0 and <= MaxSize;

    /// <summary>Starts reading the host's messages; a second call does nothing.</summary>
    public void Start()
    {
        lock (_gate) _read ??= Task.Run(ReadAsync);
    }

    /// <summary>Sends input bytes, as binary messages of at most <see cref="MaxMessageBytes"/> each, in order.</summary>
    public async Task SendInputAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancel = default)
    {
        if (bytes.IsEmpty) return;
        await _send.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            for (var start = 0; start < bytes.Length; start += MaxMessageBytes)
            {
                var chunk = bytes.Slice(start, Math.Min(MaxMessageBytes, bytes.Length - start));
                await _socket.SendAsync(chunk, WebSocketMessageType.Binary, true, cancel).ConfigureAwait(false);
            }
        }
        finally
        {
            _send.Release();
        }
    }

    /// <summary>Asks the host to size the session: <c>{ type: "resize", cols, rows }</c>.</summary>
    public async Task ResizeAsync(int cols, int rows, CancellationToken cancel = default)
    {
        if (!IsSize(cols)) throw new ArgumentOutOfRangeException(nameof(cols));
        if (!IsSize(rows)) throw new ArgumentOutOfRangeException(nameof(rows));
        var message = JsonSerializer.SerializeToUtf8Bytes(new { type = "resize", cols, rows });
        await _send.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(message, WebSocketMessageType.Text, true, cancel).ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    /// <summary>Closes the socket; the session and its CLI go on.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var brief = new CancellationTokenSource(1_000);
            try { await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, brief.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }
        _stop.Cancel();
        Task? read;
        lock (_gate) read = _read;
        if (read is not null) await read.ConfigureAwait(false);
        _socket.Dispose();
        RaiseClosed(TermCloseCode.Normal, "");
        _stop.Dispose();
        _send.Dispose();
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[MaxMessageBytes];
        var text = new ArrayBufferWriter<byte>();
        try
        {
            for (;;)
            {
                var read = await _socket.ReceiveAsync(buffer.AsMemory(), _stop.Token).ConfigureAwait(false);
                if (read.MessageType == WebSocketMessageType.Close)
                {
                    RaiseClosed((int)(_socket.CloseStatus ?? WebSocketCloseStatus.Empty), _socket.CloseStatusDescription ?? "");
                    return;
                }
                if (read.MessageType == WebSocketMessageType.Binary)
                {
                    if (read.Count > 0) Output?.Invoke(buffer.AsMemory(0, read.Count));
                    continue;
                }
                if (text.WrittenCount + read.Count <= MaxMessageBytes) text.Write(buffer.AsSpan(0, read.Count));
                if (!read.EndOfMessage) continue;
                OnText(text.WrittenMemory);
                text.ResetWrittenCount();
            }
        }
        catch (OperationCanceledException)
        {
            RaiseClosed(TermCloseCode.Normal, "");
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException)
        {
            RaiseClosed(TermCloseCode.Abnormal, e.Message);
        }
    }

    /// <summary>A host text message: a resize or the exit; any other is not acted on.</summary>
    private void OnText(ReadOnlyMemory<byte> utf8)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8);
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
                return;
            if (type.ValueEquals("resize"))
            {
                if (!Size(message, "cols", out var cols) || !Size(message, "rows", out var rows)) return;
                bool? owned = message.TryGetProperty("owned", out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? value.GetBoolean() : null;
                Resized?.Invoke(cols, rows, owned);
            }
            else if (type.ValueEquals("exit") && message.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var exit))
            {
                Exited?.Invoke(exit);
            }
        }
        catch (JsonException)
        {
        }
    }

    private static bool Size(JsonElement message, string name, out int value)
    {
        value = 0;
        return message.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value) && IsSize(value);
    }

    private void RaiseClosed(int code, string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) Closed?.Invoke(code, reason);
    }
}
