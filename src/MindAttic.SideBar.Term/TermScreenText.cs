using System.Buffers.Binary;
using System.Text;

namespace MindAttic.SideBar.Term;

/// <summary>
/// A session's visible screen as plain text (M.ORCH-T4071), what a <see cref="TermHelloFlags.ScreenText"/> request gets back in
/// a <see cref="TermFrameKind.Screen"/> frame: whether its CLI is <see cref="TermActivity.Asking"/>, the session's size, and the
/// visible rows top to bottom, each with its trailing blanks trimmed and the blank rows at the bottom left out. The payload is
/// <c>u8 asking | u16 cols | u16 rows | UTF-8 rows joined by '\n'</c>.
/// </summary>
public sealed record TermScreenText(bool Asking, ushort Cols, ushort Rows, IReadOnlyList<string> Lines)
{
    /// <summary>The Hello that asks a host for its screen as <paramref name="viewerId"/>: protocol
    /// <see cref="TermProtocol.ScreenTextVersion"/>, no size, read-only, with <see cref="TermHelloFlags.ScreenText"/>.</summary>
    public static byte[] Hello(string viewerId)
    {
        var payload = TermProtocol.Hello(TermProtocol.ScreenTextVersion, 0, 0, interactive: false, viewerId);
        payload[6] |= (byte)TermHelloFlags.ScreenText;
        return payload;
    }

    /// <summary>The Hello that watches a host's screen (M.ORCH-T5749): <see cref="Hello"/> with
    /// <see cref="TermHelloFlags.WatchScreen"/>, and in its columns the most screens a second to send.</summary>
    public static byte[] WatchHello(string viewerId, int perSecond)
    {
        var payload = Hello(viewerId);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)Math.Clamp(perSecond, 1, ushort.MaxValue));
        payload[6] |= (byte)TermHelloFlags.WatchScreen;
        return payload;
    }

    /// <summary>A host's Hello to a viewer it lets watch: its usual one, then the flag that says so.</summary>
    public static byte[] WatchReply(ushort protocol, ushort cols, ushort rows) =>
        [.. TermProtocol.Hello(protocol, cols, rows), (byte)TermHelloFlags.WatchScreen];

    /// <summary>The rows as a screen shows them: each row's trailing blanks trimmed, then the blank rows at the end dropped.</summary>
    public static IReadOnlyList<string> Trim(IEnumerable<string> rows)
    {
        var lines = rows.Select(r => r.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>This screen as a <see cref="TermFrameKind.Screen"/> payload.</summary>
    public byte[] Payload()
    {
        var text = Encoding.UTF8.GetBytes(string.Join('\n', Lines));
        var payload = new byte[5 + text.Length];
        payload[0] = Asking ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1), Cols);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(3), Rows);
        text.CopyTo(payload, 5);
        return payload;
    }

    /// <summary>A <see cref="TermFrameKind.Screen"/> payload; null when it is too short to be one.</summary>
    public static TermScreenText? Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5) return null;
        var text = Encoding.UTF8.GetString(payload[5..]);
        return new TermScreenText(payload[0] == 1, BinaryPrimitives.ReadUInt16LittleEndian(payload[1..]),
            BinaryPrimitives.ReadUInt16LittleEndian(payload[3..]), text.Length == 0 ? [] : text.Split('\n'));
    }

    /// <summary>Asks the host at the other end of <paramref name="stream"/> (a host's pipe, freshly connected) for its screen.
    /// Null when the host doesn't answer one: a host older than <see cref="TermProtocol.ScreenTextVersion"/> answers its own
    /// Hello and closes, and a host whose emulator isn't running closes after its Hello.</summary>
    public static async Task<TermScreenText?> RequestAsync(Stream stream, string viewerId, CancellationToken ct = default)
    {
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello, Hello(viewerId)), ct).ConfigureAwait(false);
        try
        {
            var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
            if (kind != TermFrameKind.Hello || TermProtocol.ReadHello(payload) is not { } hello || hello.Protocol < TermProtocol.ScreenTextVersion)
                return null;
            (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
            return kind == TermFrameKind.Screen ? Read(payload) : null;
        }
        catch (EndOfStreamException) { return null; }
    }

    /// <summary>Watches the screen of the host at the other end of <paramref name="stream"/> (a host's pipe, freshly connected)
    /// until the host closes it or <paramref name="ct"/> cancels (M.ORCH-T5749): <paramref name="onScreen"/> gets the screen at once,
    /// then each one that differs, at most <paramref name="perSecond"/> a second. False, with no screen, when the host can't be
    /// watched because it is from before this (CLIs outlive a deploy): ask it with <see cref="RequestAsync"/> on a new pipe
    /// instead. True when the watch ended; a host whose emulator isn't running ends it without a screen.</summary>
    public static async Task<bool> WatchAsync(Stream stream, string viewerId, int perSecond, Action<TermScreenText> onScreen, CancellationToken ct = default)
    {
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello, WatchHello(viewerId, perSecond)), ct).ConfigureAwait(false);
        var watching = false;
        try
        {
            var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
            // A host's usual Hello has no flags byte: one without it is a host that doesn't know the flag.
            if (kind != TermFrameKind.Hello || payload.Length < 7 || ((TermHelloFlags)payload[6] & TermHelloFlags.WatchScreen) == 0) return false;
            watching = true;
            while (true)
            {
                (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
                if (kind == TermFrameKind.Screen && Read(payload) is { } screen) onScreen(screen);
            }
        }
        catch (EndOfStreamException) { return watching; }
    }
}
