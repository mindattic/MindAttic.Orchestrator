using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace MindAttic.Orchestrator.Client.WebRelay;

/// <summary>Why a relay could not open; the message is the page's to show, and names no port, address or token.</summary>
public sealed class RelayException(string message) : Exception(message);

/// <summary>What the page sends a relayed socket, kept in the order it was sent.</summary>
internal abstract record RelayOut
{
    public sealed record Text(string Value) : RelayOut;
    public sealed record Binary(byte[] Value) : RelayOut;
    public sealed record Close(int Code, string Reason) : RelayOut;
}

internal static class Relay
{
    public const int CloseNormal = 1000;
    public const int CloseNoStatus = 1005;
    public const int CloseAbnormal = 1006;
    public const int CloseTooBig = 1009;
    public const string Lost = "connection lost";

    // No setting holds these; they are the relays' limits, in one place, as in the Tauri app's relay.rs and term.rs.
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(1);

    /// <summary>A WebSocket close reason is at most 123 UTF-8 bytes.</summary>
    private const int MaxReasonBytes = 123;

    /// <summary>The loopback socket at <paramref name="uri"/>, opened, or null; why it failed is not passed on to the page.</summary>
    public static async Task<ClientWebSocket?> ConnectAsync(Uri uri, CancellationToken cancel)
    {
        var socket = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await socket.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
            return socket;
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or HttpRequestException)
        {
            socket.Dispose();
            cancel.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Sends a normal close when the socket can still send one, waiting briefly, then disposes it.</summary>
    public static async Task CloseQuietlyAsync(WebSocket socket)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var brief = new CancellationTokenSource(CloseWait);
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, brief.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        }
        socket.Dispose();
    }

    /// <summary>The page's close reason, at most <paramref name="chars"/> characters and short enough for a close frame.</summary>
    public static string Reason(string reason, int chars)
    {
        if (reason.Length > chars) reason = reason[..chars];
        while (Encoding.UTF8.GetByteCount(reason) > MaxReasonBytes) reason = reason[..^1];
        return reason;
    }
}

/// <summary>
/// One relayed socket: the page's messages are sent in order by one writer, the host's are read by one reader, which stops
/// reading while the page has not acknowledged <see cref="Unread"/> of what it was given, so a page that stopped reading backs
/// up into UiHost. It ends once, telling the page its close code and reason unless the page is gone.
/// </summary>
internal abstract class RelayConnection(int id, ClientWebSocket socket, Action<int, string> onClosed)
{
    private readonly Channel<RelayOut> _out = Channel.CreateUnbounded<RelayOut>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private TaskCompletionSource _acked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _ackCount;
    private int _ended;

    public int Id => id;

    protected ClientWebSocket Socket => socket;

    protected CancellationToken Stopping => _stop.Token;

    /// <summary>How much the page may hold unacknowledged, in <see cref="Delivered"/>'s units.</summary>
    protected abstract long Unread { get; }

    /// <summary>The largest message the page may send, in UTF-8 or raw bytes; a larger one ends the connection with 1009.</summary>
    protected abstract int MaxSendBytes { get; }

    protected abstract string TooBigReason { get; }

    /// <summary>What has been given to the page so far, in frames or bytes.</summary>
    protected long Delivered { get; set; }

    public void Start()
    {
        _ = Task.Run(WriteAsync);
        _ = Task.Run(ReadLoopAsync);
    }

    public void Queue(RelayOut message) => _out.Writer.TryWrite(message);

    /// <summary>The page says how much of this connection's output it has taken so far.</summary>
    public void Ack(long count)
    {
        Volatile.Write(ref _ackCount, count);
        Interlocked.Exchange(ref _acked, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    /// <summary>Ends the connection without telling the page: it was replaced, or the page is gone.</summary>
    public void Drop() => _ = EndAsync(Relay.CloseNormal, "", tell: false);

    /// <summary>The host's messages, read until the connection ends; it returns or throws when it does.</summary>
    protected abstract Task ReadAsync();

    /// <summary>A text message from the page, as it goes to UiHost.</summary>
    protected virtual string Outgoing(string text) => text;

    /// <summary>The page asked to close: true ends the connection now, false sends the close and waits for the host's.</summary>
    protected abstract bool EndsOnClose { get; }

    /// <summary>Waits while the page holds <see cref="Unread"/> or more unacknowledged.</summary>
    protected async Task WaitForRoomAsync()
    {
        for (;;)
        {
            var acked = Volatile.Read(ref _acked);
            if (Delivered - Volatile.Read(ref _ackCount) < Unread) return;
            await acked.Task.WaitAsync(_stop.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Hands something to the page; a page that throws is gone, and the connection ends without telling it.</summary>
    protected bool Deliver(Action toPage)
    {
        try
        {
            toPage();
            return true;
        }
        catch (Exception)
        {
            Drop();
            return false;
        }
    }

    /// <summary>The host closed: its code and reason, or 1005 when it gave none.</summary>
    protected Task HostClosedAsync() =>
        EndAsync(socket.CloseStatus is { } status ? (int)status : Relay.CloseNoStatus, socket.CloseStatusDescription ?? "");

    protected async Task EndAsync(int code, string reason, bool tell = true)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        _out.Writer.TryComplete();
        if (await _send.WaitAsync(Relay.CloseWait).ConfigureAwait(false))
        {
            try { await Relay.CloseQuietlyAsync(socket).ConfigureAwait(false); }
            finally { _send.Release(); }
        }
        _stop.Cancel();
        socket.Dispose();
        if (tell) onClosed(code, reason);
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            await ReadAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            await EndAsync(Relay.CloseAbnormal, Relay.Lost).ConfigureAwait(false);
        }
    }

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var message in _out.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                switch (message)
                {
                    case RelayOut.Close when EndsOnClose:
                        await EndAsync(Relay.CloseNormal, "").ConfigureAwait(false);
                        return;
                    case RelayOut.Close close:
                        await SendLockedAsync(() => socket.CloseOutputAsync((WebSocketCloseStatus)close.Code, close.Reason, _stop.Token)).ConfigureAwait(false);
                        break;
                    // The page's text is measured as it sent it, before Outgoing, as the Rust relays do.
                    case RelayOut.Text text when Encoding.UTF8.GetByteCount(text.Value) > MaxSendBytes:
                        await EndAsync(Relay.CloseTooBig, TooBigReason).ConfigureAwait(false);
                        return;
                    case RelayOut.Binary binary when binary.Value.Length > MaxSendBytes:
                        await EndAsync(Relay.CloseTooBig, TooBigReason).ConfigureAwait(false);
                        return;
                    case RelayOut.Text text:
                        var utf8 = Encoding.UTF8.GetBytes(Outgoing(text.Value));
                        await SendLockedAsync(() => socket.SendAsync(utf8, WebSocketMessageType.Text, true, _stop.Token)).ConfigureAwait(false);
                        break;
                    case RelayOut.Binary binary:
                        await SendLockedAsync(() => socket.SendAsync(binary.Value, WebSocketMessageType.Binary, true, _stop.Token)).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            await EndAsync(Relay.CloseAbnormal, Relay.Lost).ConfigureAwait(false);
        }
    }

    private async Task SendLockedAsync(Func<Task> send)
    {
        await _send.WaitAsync(_stop.Token).ConfigureAwait(false);
        try { await send().ConfigureAwait(false); }
        finally { _send.Release(); }
    }
}
