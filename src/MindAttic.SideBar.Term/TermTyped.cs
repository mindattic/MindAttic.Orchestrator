using System.Buffers.Binary;

namespace MindAttic.SideBar.Term;

/// <summary>
/// What a person has typed in a session (M.ORCH-T5550), what a <see cref="TermHelloFlags.Typed"/> request gets back in a
/// <see cref="TermFrameKind.Typed"/> frame: when a person's viewer last typed (null: not since the host started), and whether
/// something typed since the last Enter, double Escape or cleared line is still unsent. A send-keys viewer's input
/// (<see cref="TermProtocol.IsSendKeys"/>) isn't a person's. The payload is <c>i64 unix milliseconds (0: never) | u8 unsent</c>.
/// </summary>
public sealed record TermTyped(DateTime? AtUtc, bool Unsent)
{
    /// <summary>The Hello that asks a host what was typed as <paramref name="viewerId"/>: the screen request's
    /// (<see cref="TermScreenText.Hello"/>) with <see cref="TermHelloFlags.Typed"/>.</summary>
    public static byte[] Hello(string viewerId)
    {
        var payload = TermScreenText.Hello(viewerId);
        payload[6] |= (byte)TermHelloFlags.Typed;
        return payload;
    }

    /// <summary>This as a <see cref="TermFrameKind.Typed"/> payload.</summary>
    public byte[] Payload()
    {
        var payload = new byte[9];
        BinaryPrimitives.WriteInt64LittleEndian(payload, AtUtc is { } at ? new DateTimeOffset(at, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0);
        payload[8] = Unsent ? (byte)1 : (byte)0;
        return payload;
    }

    /// <summary>A <see cref="TermFrameKind.Typed"/> payload; null when it is too short to be one.</summary>
    public static TermTyped? Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 9) return null;
        var at = BinaryPrimitives.ReadInt64LittleEndian(payload);
        return new TermTyped(at > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime : null, payload[8] == 1);
    }

    /// <summary>Asks the host at the other end of <paramref name="stream"/> (a host's pipe, freshly connected) what a person has
    /// typed. Null is unknown, never "nothing typed": a host started before M.ORCH-T5550 can't say.</summary>
    public static async Task<TermTyped?> RequestAsync(Stream stream, string viewerId, CancellationToken ct = default)
    {
        await stream.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello, Hello(viewerId)), ct).ConfigureAwait(false);
        try
        {
            var (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
            if (kind != TermFrameKind.Hello || TermProtocol.ReadHello(payload) is not { } hello || hello.Protocol < TermProtocol.ScreenTextVersion)
                return null;
            (kind, payload) = await TermProtocol.ReadFrameAsync(stream, ct).ConfigureAwait(false);
            return kind == TermFrameKind.Typed ? Read(payload) : null;
        }
        catch (EndOfStreamException) { return null; }
    }
}
