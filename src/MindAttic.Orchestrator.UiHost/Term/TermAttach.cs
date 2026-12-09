using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Flow;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.UiHost.Term;

/// <summary>The first text frame of a <c>/term</c> socket: the launch token, the TermHost session to attach to and the size the
/// page would show (0 for the host's default).</summary>
public sealed record TermAttachRequest(string Token, string SessionId, ushort Cols, ushort Rows)
{
    /// <summary>The longest session id taken.</summary>
    public const int MaxSessionId = 128;

    /// <summary>The request in <paramref name="json"/>; null when it isn't one (not an object, no token or session id).</summary>
    public static TermAttachRequest? Parse(string json)
    {
        JsonObject? frame;
        try { frame = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
        if (frame is null || Text(frame["token"]) is not { Length: > 0 } token
            || Text(frame["sessionId"]) is not { Length: > 0 and <= MaxSessionId } session) return null;
        return new(token, session, Dimension(frame["cols"]), Dimension(frame["rows"]));
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static ushort Dimension(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<int>(out var n) ? (ushort)Math.Clamp(n, 0, ushort.MaxValue) : (ushort)0;
}

/// <summary>
/// One <c>/term</c> socket attached to a TermHost session (M.ORCH-T3692, docs/electron/protocol.md section 6): the same attach
/// the WPF TerminalView's <c>RelayConnection</c> makes over the session's frame stream (an interactive owner's Hello), its frames
/// carried to and from the page as WebSocket messages. Host to page: the Replay's data and re-asserted modes, then each Output,
/// as binary; Size and the Replay's size as <c>{type:"resize",cols,rows[,owned]}</c>; Exit as <c>{type:"exit",code}</c>. Page
/// to host: binary as Input, <c>{type:"resize",cols,rows}</c> as Resize. Nothing about the host's wire changes.
/// <paramref name="page"/> counts each WebSocket message and <paramref name="pipe"/> each host frame, sent and received as the
/// UiHost sees them (M.ORCH-T3928). With <see cref="Reattach"/> (a peer machine's CLI, M.ORCH-T4211) a host stream that drops is
/// opened again and greeted with a new Hello, as WPF's mirrored tab does, the keys typed meanwhile held and sent after it;
/// the page is told, as output in its pane, that it is reconnecting and when the held keys passed their bound (M.ORCH-T4248).
/// </summary>
internal sealed class TermAttach(WebSocket socket, Stream host, FlowCounter? page = null, FlowCounter? pipe = null)
{
    /// <summary>The most bytes one WebSocket message carries either way (architecture.md: <c>/term</c> frames 64 KB); a bigger
    /// output frame goes as several messages, a bigger message from the page closes the socket (1009).</summary>
    public const int MaxMessageBytes = 64 * 1024;

    /// <summary>The size a Hello asks for when the page gave none, as <c>RelayConnection</c>'s.</summary>
    public const ushort DefaultCols = 120, DefaultRows = 30;

    /// <summary>How the UiHost names itself in its Hello (the host logs it).</summary>
    public static string ViewerId => TermProtocol.LogSafeId(TermProtocol.ViewerIdOn($"uihost-{Environment.ProcessId}"));

    /// <summary>Only watch: the Hello says neither interactive nor owner, so the host takes no keys or size from this page.</summary>
    public bool Watch { get; set; }

    /// <summary>Opens the host's stream again once it dropped, and says whether to only watch it now; null from it when the
    /// session is gone, which ends the attach. Unset, a dropped stream ends the attach.</summary>
    public Func<CancellationToken, Task<(Stream Host, bool Watch)?>>? Reattach { get; init; }

    /// <summary>The most bytes typed while the host's stream is down that are held for the next attach (the
    /// <c>MirrorPendingInputMaxBytes</c> setting); past it none of them is sent.</summary>
    public int PendingInputMaxBytes { get; init; }

    /// <summary>The machine the session is on, as the reconnecting notice names it; null says "the session".</summary>
    public string? Peer { get; init; }

    /// <summary>What the page shows while the host's stream is opened again, as <c>RelayConnection.ReconnectingNotice</c>.</summary>
    internal static string ReconnectingNotice(string? peer) =>
        Notice($"Reconnecting to {(string.IsNullOrWhiteSpace(peer) ? "the session" : peer.Trim())}…");

    /// <summary>What the page shows once keys typed while the stream is down pass <paramref name="maxBytes"/>, as
    /// <c>RelayConnection.HoldInput</c>'s.</summary>
    internal static string DroppedNotice(int maxBytes) => Notice($"Keys typed while reconnecting passed {maxBytes} bytes: none of them will be sent.");

    private static string Notice(string text) => $"\r\n\u001b[33m{text}\u001b[0m\r\n";

    // Writes to the host and what is held while it is down, one at a time; so are the page's messages, which both directions send.
    private readonly SemaphoreSlim hostGate = new(1, 1);
    private readonly SemaphoreSlim pageGate = new(1, 1);
    private readonly MemoryStream held = new();
    private bool down, overflowed, exited;
    private ushort cols = DefaultCols, rows = DefaultRows;

    /// <summary>Sends the Hello, then carries frames both ways until either side closes or <paramref name="ct"/> cancels; closes
    /// the socket with 1000 when the host's stream ends. Never throws for a side going away.</summary>
    public async Task RunAsync(ushort cols, ushort rows, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (cols > 0) this.cols = cols;
        if (rows > 0) this.rows = rows;
        await WriteHostAsync(Hello(), stop.Token).ConfigureAwait(false);

        var fromHost = HostToPageAsync(stop.Token);
        var fromPage = PageToHostAsync(stop.Token);
        // The host ended first: the page's close answering ours ends the reader, given a moment before the socket is dropped.
        if (await Task.WhenAny(fromHost, fromPage).ConfigureAwait(false) == fromHost)
            await Task.WhenAny(fromPage, Task.Delay(CloseGrace, stop.Token)).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(Quietly(fromHost), Quietly(fromPage)).ConfigureAwait(false);
        if (socket.State == WebSocketState.CloseReceived)
            await Quietly(socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None)).ConfigureAwait(false);
    }

    /// <summary>How long, once the host's stream ended and the socket's close was sent, the page's close is waited for.</summary>
    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(2);

    private byte[] Hello() => TermProtocol.Frame(TermFrameKind.Hello,
        TermProtocol.Hello(TermProtocol.MultiViewer, cols, rows, interactive: !Watch, ViewerId, owner: !Watch));

    private async Task HostToPageAsync(CancellationToken ct)
    {
        do await ReadHostAsync(ct).ConfigureAwait(false);
        while (!exited && Reattach is not null && await ReattachedAsync(ct).ConfigureAwait(false));
        if (socket.State == WebSocketState.Open)
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "the session's host closed", ct).ConfigureAwait(false);
    }

    /// <summary>The host's stream dropped: opens it again, says Hello and sends the keys held meanwhile. False when the session
    /// is gone. A stream that drops again before the Hello is through keeps what is held for the next one.</summary>
    private async Task<bool> ReattachedAsync(CancellationToken ct)
    {
        await hostGate.WaitAsync(ct).ConfigureAwait(false);
        down = true;
        hostGate.Release();
        await SendBinaryAsync(Encoding.UTF8.GetBytes(ReconnectingNotice(Peer)), ct).ConfigureAwait(false);
        if (await Reattach!(ct).ConfigureAwait(false) is not { } next) return false;
        await hostGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            host = next.Host;
            Watch = next.Watch;
            await WriteHostAsync(Hello(), ct).ConfigureAwait(false);
            if (held.Length > 0 && !Watch) await WriteHostAsync(TermProtocol.Frame(TermFrameKind.Input, held.ToArray()), ct).ConfigureAwait(false);
            held.SetLength(0);
            overflowed = false;
            down = false;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally { hostGate.Release(); }
        return true;
    }

    /// <summary>Carries the host's frames to the page until its stream ends.</summary>
    private async Task ReadHostAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var (kind, payload) = await TermProtocol.ReadFrameAsync(host, ct).ConfigureAwait(false);
                pipe?.Received(FrameHeaderBytes + payload.Length);
                switch (kind)
                {
                    case TermFrameKind.Replay when TermProtocol.ReadReplay(payload) is { } replay:
                        await SendTextAsync(new JsonObject { ["type"] = "resize", ["cols"] = replay.Cols, ["rows"] = replay.Rows }, ct).ConfigureAwait(false);
                        await SendBinaryAsync(replay.Data, ct).ConfigureAwait(false);
                        await SendBinaryAsync(replay.Reassert, ct).ConfigureAwait(false);
                        break;
                    case TermFrameKind.Output:
                        await SendBinaryAsync(payload, ct).ConfigureAwait(false);
                        break;
                    case TermFrameKind.Size when TermProtocol.ReadSizeOwner(payload) is { } size:
                        var resize = new JsonObject { ["type"] = "resize", ["cols"] = size.Cols, ["rows"] = size.Rows };
                        if (size.Owned is { } owned) resize["owned"] = owned;
                        await SendTextAsync(resize, ct).ConfigureAwait(false);
                        break;
                    case TermFrameKind.Exit:
                        exited = true;
                        await SendTextAsync(new JsonObject { ["type"] = "exit", ["code"] = TermProtocol.ReadExit(payload) }, ct).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException or ObjectDisposedException) { }
    }

    private async Task PageToHostAsync(CancellationToken ct)
    {
        var buffer = new byte[MaxMessageBytes];
        while (true)
        {
            WebSocketMessageType type;
            int count;
            try { (type, count) = await TermSocket.ReceiveAsync(socket, buffer, ct).ConfigureAwait(false); }
            catch (TermSocket.TooBigException)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, $"over {MaxMessageBytes} bytes", ct).ConfigureAwait(false);
                return;
            }
            if (type != WebSocketMessageType.Close) page?.Received(count);
            switch (type)
            {
                case WebSocketMessageType.Close:
                    return;
                case WebSocketMessageType.Binary when count > 0:
                    await ToHostAsync(TermFrameKind.Input, buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    break;
                case WebSocketMessageType.Text when Resize(Encoding.UTF8.GetString(buffer, 0, count)) is { } size:
                    (cols, rows) = size;
                    await ToHostAsync(TermFrameKind.Resize, TermProtocol.Size(size.Cols, size.Rows), ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>Writes a page's frame to the host; while the host's stream is down (or on finding it so) keys are held for the
    /// next attach, up to <see cref="PendingInputMaxBytes"/>, and a size waits for its Hello.</summary>
    private async Task ToHostAsync(TermFrameKind kind, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        await hostGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!down)
            {
                try
                {
                    await WriteHostAsync(TermProtocol.Frame(kind, payload.Span), ct).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (Reattach is not null && ex is IOException or ObjectDisposedException) { down = true; }
            }
            if (kind != TermFrameKind.Input || overflowed) return;
            if (held.Length + payload.Length <= PendingInputMaxBytes) held.Write(payload.Span);
            else
            {
                overflowed = true;
                held.SetLength(0);
                OrchestratorLog.For(UiHostOptions.Component).Information("Keys typed into a peer's terminal while its stream was down passed {Bytes} bytes; dropped", PendingInputMaxBytes);
                await SendBinaryAsync(Encoding.UTF8.GetBytes(DroppedNotice(PendingInputMaxBytes)), ct).ConfigureAwait(false);
            }
        }
        finally { hostGate.Release(); }
    }

    /// <summary>The size in a page's <c>{type:"resize",cols,rows}</c>; null for any other text, or a size of 0.</summary>
    internal static (ushort Cols, ushort Rows)? Resize(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || (string?)o["type"] != "resize") return null;
            var cols = (int?)o["cols"] ?? 0;
            var rows = (int?)o["rows"] ?? 0;
            return cols > 0 && rows > 0 ? ((ushort)Math.Min(cols, ushort.MaxValue), (ushort)Math.Min(rows, ushort.MaxValue)) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>A host frame's kind byte and length before its payload (<see cref="TermProtocol.Frame"/>).</summary>
    private const int FrameHeaderBytes = 5;

    private ValueTask WriteHostAsync(byte[] frame, CancellationToken ct)
    {
        pipe?.Sent(frame.Length);
        return host.WriteAsync(frame, ct);
    }

    private Task SendTextAsync(JsonObject message, CancellationToken ct) => SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, ct);

    private async Task SendAsync(ReadOnlyMemory<byte> bytes, WebSocketMessageType type, CancellationToken ct)
    {
        await pageGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            page?.Sent(bytes.Length);
            await socket.SendAsync(bytes, type, true, ct).ConfigureAwait(false);
        }
        finally { pageGate.Release(); }
    }

    private async Task SendBinaryAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        for (var at = 0; at < bytes.Length; at += MaxMessageBytes)
            await SendAsync(bytes.Slice(at, Math.Min(MaxMessageBytes, bytes.Length - at)), WebSocketMessageType.Binary, ct).ConfigureAwait(false);
    }

    private static async Task Quietly(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException
                                       or InvalidOperationException) { }
    }
}
