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
/// UiHost sees them (M.ORCH-T3928).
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

    /// <summary>Sends the Hello, then carries frames both ways until either side closes or <paramref name="ct"/> cancels; closes
    /// the socket with 1000 when the host's stream ends. Never throws for a side going away.</summary>
    public async Task RunAsync(ushort cols, ushort rows, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await WriteHostAsync(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.MultiViewer,
            cols > 0 ? cols : DefaultCols, rows > 0 ? rows : DefaultRows, interactive: true, ViewerId, owner: true)), stop.Token).ConfigureAwait(false);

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

    private async Task HostToPageAsync(CancellationToken ct)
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
                        await SendTextAsync(new JsonObject { ["type"] = "exit", ["code"] = TermProtocol.ReadExit(payload) }, ct).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or InvalidDataException or ObjectDisposedException)
        {
            if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "the session's host closed", ct).ConfigureAwait(false);
        }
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
                    await WriteHostAsync(TermProtocol.Frame(TermFrameKind.Input, buffer.AsSpan(0, count)), ct).ConfigureAwait(false);
                    break;
                case WebSocketMessageType.Text when Resize(Encoding.UTF8.GetString(buffer, 0, count)) is { } size:
                    await WriteHostAsync(TermProtocol.Frame(TermFrameKind.Resize, TermProtocol.Size(size.Cols, size.Rows)), ct).ConfigureAwait(false);
                    break;
            }
        }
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

    private Task SendTextAsync(JsonObject message, CancellationToken ct) => SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, ct).AsTask();

    private ValueTask SendAsync(ReadOnlyMemory<byte> bytes, WebSocketMessageType type, CancellationToken ct)
    {
        page?.Sent(bytes.Length);
        return socket.SendAsync(bytes, type, true, ct);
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
