using System.Buffers.Binary;
using System.Text;

namespace MindAttic.SideBar.Term;

/// <summary>
/// The kind byte of a CliHost pipe frame (M.ORCH-T924, spike docs/spikes/cli-host-viewer.md section 5).
/// </summary>
public enum TermFrameKind : byte
{
    // Host -> viewer.

    /// <summary>What a viewer gets on attach: u16 cols | u16 rows | u32 <see cref="TermModes"/> | u32 dataLen | data |
    /// re-asserted modes (the rest). Write data and the rest to the renderer, in that order.</summary>
    Replay = 1,

    /// <summary>Empty: everything after it is the live stream.</summary>
    Live = 2,

    /// <summary>Raw VT output, as the CLI wrote it.</summary>
    Output = 3,

    /// <summary>u32 <see cref="TermModes"/>, sent whenever a tracked mode changes.</summary>
    Modes = 4,

    /// <summary>i32 exit code: the CLI has exited (sent on attach too, once it has).</summary>
    Exit = 5,

    /// <summary>u16 cols | u16 rows: the session's size, sent whenever it changes. From protocol 2 a third byte follows, 1 when
    /// the viewer it goes to owns the size (M.ORCH-T930), and it is also sent when only the owner changed, and on attach
    /// before the Replay. A viewer that doesn't own the size shows the session at this size and letterboxes.</summary>
    Size = 6,

    /// <summary>UTF-8 text: the window title (the CLI's last OSC 0/2, else the host's <c>--title</c>).</summary>
    Title = 7,

    /// <summary>Who holds the keyboard (M.ORCH-T2558, <see cref="TermProtocol.Holder"/>): u8 1 when it is this viewer, then the
    /// holder's machine name, UTF-8. Sent to every protocol 2 viewer when the holder changes, and to a viewer whose keys were
    /// dropped because another holds it. An older host sent it empty when two viewers typed within
    /// <see cref="TermProtocol.TypingWindow"/> of each other (M.ORCH-T930).</summary>
    Typing = 8,

    /// <summary>u8: 1 when the owner paused the broadcast of this session, 0 when it resumed (M.ORCH-T935). Only the team gateway
    /// sends it, and only to remote viewers; a host never does. While paused no Output, Replay data or Title follows.</summary>
    Paused = 9,

    /// <summary>The session's visible screen as text (protocol 3, M.ORCH-T4071, <see cref="TermScreenText"/>): the answer to a
    /// <see cref="TermHelloFlags.ScreenText"/> Hello, sent after the host's Hello; the host then closes the pipe, or with
    /// <see cref="TermHelloFlags.WatchScreen"/> sends another each time the text differs.</summary>
    Screen = 10,

    /// <summary>What a person has typed (M.ORCH-T5550, <see cref="TermTyped"/>): the answer to a
    /// <see cref="TermHelloFlags.Typed"/> Hello, sent after the host's Hello; the host then closes the pipe.</summary>
    Typed = 11,

    // Both ways.

    /// <summary>u16 protocol | u16 cols | u16 rows, and from protocol 2 (viewer to host) u8 flags (<see cref="TermHelloFlags"/>)
    /// and the viewer's id as UTF-8. A viewer opens with it; the host answers with the protocol the two will speak (the
    /// viewer's, when the host speaks it) and the session's size, or with its own protocol when it doesn't speak the viewer's,
    /// and then closes the pipe.</summary>
    Hello = 0x10,

    // Viewer -> host.

    /// <summary>Bytes for the ConPTY's input, as the renderer produced them (win32-input-mode VT, pastes).</summary>
    Input = 0x11,

    /// <summary>u16 cols | u16 rows: the size this viewer would show. Applied only while the viewer owns the size (M.ORCH-T930);
    /// otherwise kept, and applied once it takes the size.</summary>
    Resize = 0x12,

    /// <summary>Empty (protocol 2): this interactive viewer takes the size explicitly (M.ORCH-T930).</summary>
    TakeSize = 0x13,

    // Viewer -> team gateway.

    /// <summary>UTF-8: a fresh bearer token for the stream this viewer holds through a team gateway (M.ORCH-T1041). The gateway
    /// validates it as it did the token the stream was opened with and, when it is good for the same member and as much access,
    /// lets the stream last until it expires. It never reaches a host, and is never sent over a host's pipe.</summary>
    RefreshToken = 0x20,
}

/// <summary>The flags byte of a protocol 2 Hello from a viewer.</summary>
[Flags]
public enum TermHelloFlags : byte
{
    /// <summary>No flags: a read-only viewer.</summary>
    None = 0,
    /// <summary>The viewer may type and own the size; without it the host drops its Input, Resize and TakeSize frames.</summary>
    Interactive = 1,
    /// <summary>The owner's own viewer (M.ORCH-T2806, docs/MESH_ARCHITECTURE.md c): the local dashboard, or a viewer the gateway let
    /// in with the owner's or a mesh peer's token (the gateway sets or clears it, whatever the viewer sent). Between two such viewers
    /// the keyboard passes on the first keystroke, never dropping one.</summary>
    Owner = 2,
    /// <summary>Protocol 3 (M.ORCH-T4071): the viewer only asks for the screen as text. The host answers Hello and a
    /// <see cref="TermFrameKind.Screen"/> frame and closes, without attaching it, replaying or giving it the size.</summary>
    ScreenText = 4,
    /// <summary>Set with <see cref="ScreenText"/> (M.ORCH-T5550): the viewer only asks what a person has typed. The host answers
    /// Hello and a <see cref="TermFrameKind.Typed"/> frame and closes. A protocol 3 host from before it answers with its screen
    /// instead, so asking never attaches to one.</summary>
    Typed = 8,
    /// <summary>Set with <see cref="ScreenText"/> (M.ORCH-T5749): the viewer watches the screen as text, at most the Hello's columns
    /// times a second. The host's Hello carries this flag back, then come <see cref="TermFrameKind.Screen"/> frames until either
    /// side closes, without attaching the viewer or giving it the size. A protocol 3 host from before it answers a Hello without
    /// the flag and one screen, so a watch never attaches to one.</summary>
    WatchScreen = 16,
}

/// <summary>A viewer's Hello. A protocol 1 Hello, which has no flags, is interactive with no id and not the owner's.</summary>
public sealed record TermHello(ushort Protocol, ushort Cols, ushort Rows, bool Interactive, string ViewerId, bool Owner = false, bool ScreenText = false, bool Typed = false, bool WatchScreen = false);

/// <summary>The sticky terminal modes the host tracks from the CLI's output, as the bits of a Modes or Replay frame.</summary>
[Flags]
public enum TermModes : uint
{
    /// <summary>No mode set.</summary>
    None = 0,
    /// <summary><c>?2004</c>: a paste should be wrapped in <c>ESC[200~</c> and <c>ESC[201~</c>.</summary>
    BracketedPaste = 1,
    /// <summary><c>?25</c> (on unless the CLI hid it).</summary>
    CursorVisible = 2,
    /// <summary><c>?1049</c>, <c>?47</c> or <c>?1047</c>: the alternate screen buffer.</summary>
    AltScreen = 4,
    /// <summary><c>?1</c>: application cursor keys.</summary>
    AppCursorKeys = 8,
    /// <summary><c>?1000</c>, <c>?1002</c> or <c>?1003</c>: mouse tracking.</summary>
    Mouse = 16,
    /// <summary><c>?1006</c>: SGR mouse encoding.</summary>
    MouseSgr = 32,
    /// <summary><c>?1004</c>: focus in and out events.</summary>
    FocusEvents = 64,
    /// <summary><c>?2026</c>: synchronized output.</summary>
    SyncOutput = 128,
}

/// <summary>How a host's protocol compares to the ones a viewer speaks.</summary>
public enum TermCompatStatus
{
    /// <summary>The host speaks a protocol the viewer speaks too.</summary>
    Compatible,

    /// <summary>The host's protocol is newer than any the viewer speaks.</summary>
    HostTooNew,

    /// <summary>The host's protocol is older than any the viewer speaks.</summary>
    HostTooOld,
}

/// <summary>The result of <see cref="TermProtocol.Check"/>: <see cref="Message"/> is empty when compatible, else a clear status for the user.</summary>
public sealed record TermCompatibility(TermCompatStatus Status, ushort HostProtocol, string Message)
{
    /// <summary>Whether the viewer can attach: the host speaks a protocol it speaks too.</summary>
    public bool Ok => Status == TermCompatStatus.Compatible;
}

/// <summary>A decoded Replay frame. <see cref="Data"/> is the ring, <see cref="Reassert"/> the modes and title to write after it.</summary>
public sealed record TermReplay(ushort Cols, ushort Rows, TermModes Modes, byte[] Data, byte[] Reassert);

/// <summary>
/// The CliHost pipe protocol (M.ORCH-T924): one pipe per session, <see cref="PipeName"/>, current user only, carrying
/// <c>u8 kind | u32 length (little-endian) | payload</c> frames. Versioned in <see cref="TermFrameKind.Hello"/>.
/// <para>Attach: the viewer sends Hello; the host answers Hello, then (protocol 2) Size, then Replay, Live, Title (when known)
/// and Exit (when the CLI has exited), then the live Output, Modes, Size, Title, Typing and Exit frames as they happen.</para>
/// <para>Protocol 1 hosts serve one viewer at a time: a new connection replaces the old one, whose pipe is closed. From
/// protocol 2 (M.ORCH-T930) a host serves any number at once: output goes to all of them, input from interactive viewers is
/// merged (tmux semantics), input from read-only viewers is dropped, and the size belongs to the interactive viewer that last
/// sent input or TakeSize; only its Resize frames apply. A protocol 2 host still accepts protocol 1 viewers, as interactive
/// ones, answering their Hello with 1.</para>
/// </summary>
public static class TermProtocol
{
    /// <summary>The protocol this build speaks.</summary>
    public const ushort Version = 3;

    /// <summary>
    /// Every protocol this build's viewer can speak (M.ORCH-T932). CliHost installs side by side and a running host keeps its
    /// binary across upgrades, so hosts of several protocols run at once. A viewer must keep speaking every version still
    /// running: drop a number from here only once no host of it can still be running (its folder is cleaned up, see
    /// <see cref="CliHostInstalls"/>), and add the new one when <see cref="Version"/> is bumped. A bump that changes frames
    /// a viewer reads needs the viewer to branch on the host's Hello protocol.
    /// </summary>
    public static readonly IReadOnlyList<ushort> Supported = [1, 2, 3];

    /// <summary>The lowest protocol that serves several viewers at once, with Size ownership, TakeSize and Typing (M.ORCH-T930).</summary>
    public const ushort MultiViewer = 2;

    /// <summary>The lowest protocol that answers a <see cref="TermHelloFlags.ScreenText"/> request (M.ORCH-T4071). Attaching is
    /// unchanged from <see cref="MultiViewer"/>, so a viewer that attaches without reading the host's record opens with that
    /// one, which every running host speaks.</summary>
    public const ushort ScreenTextVersion = 3;

    /// <summary>Two viewers' input this close together makes the host send each a <see cref="TermFrameKind.Typing"/> frame.</summary>
    public static readonly TimeSpan TypingWindow = TimeSpan.FromSeconds(2);

    /// <summary>The default for how long the keyboard holder must be idle before another viewer's keys take it (M.ORCH-T2558); the
    /// Vault's InputHandoffSeconds sets it, through the host's <c>--input-handoff</c>.</summary>
    public const int DefaultInputHandoffSeconds = 2;

    /// <summary>The default for how often a host reports its flow totals (M.ORCH-T4116); the Vault's FlowSampleMs sets it, through
    /// the host's <c>--flow-sample</c>.</summary>
    public const int DefaultFlowSampleMs = 1000;

    /// <summary>A Typing frame's payload (M.ORCH-T2558): whether the receiving viewer holds the keyboard, and the holder's machine.</summary>
    public static byte[] Holder(bool yours, string holder) => [yours ? (byte)1 : (byte)0, .. Encoding.UTF8.GetBytes(LogSafeId(holder))];

    /// <summary>A Typing frame's holder; null for an older host's empty "another viewer typed" notice.</summary>
    public static (bool Yours, string Holder)? ReadHolder(ReadOnlySpan<byte> payload) =>
        payload.Length == 0 ? null : (payload[0] == 1, LogSafeId(Encoding.UTF8.GetString(payload[1..])));

    /// <summary>The machine a viewer id names (M.ORCH-T2558): what comes before its first '/', as <see cref="ViewerIdOn"/> writes
    /// it; <paramref name="fallback"/> (the host's own machine) for an id without one.</summary>
    public static string MachineOf(string? viewerId, string fallback)
    {
        var id = LogSafeId(viewerId);
        var slash = id.IndexOf('/');
        return slash > 0 ? id[..slash] : fallback;
    }

    /// <summary>What a viewer shows for a Typing frame (M.ORCH-T2558): "" when it holds the keyboard, "Keyboard taken by X" when it
    /// held it until now (<paramref name="wasHeld"/>), "Typing: X" otherwise, and an older host's notice for an empty frame.</summary>
    public static string KeyboardText((bool Yours, string Holder)? holder, bool wasHeld) =>
        holder is not { } h ? OtherTypingText : h.Yours ? "" : wasHeld ? $"Keyboard taken by {h.Holder}" : $"Typing: {h.Holder}";

    /// <summary>An older host's Typing notice, shown for <see cref="TypingWindow"/>.</summary>
    public const string OtherTypingText = "another viewer is typing";

    /// <summary>A viewer id that names this machine, so every viewer of a session can show whose keyboard it is.</summary>
    public static string ViewerIdOn(string id) => Environment.MachineName + "/" + id;

    /// <summary>What a send-keys viewer's id starts with, after its machine's name: the orchestrator typing, not a person.</summary>
    public const string SendKeysPrefix = "send-keys-";

    /// <summary>Whether <paramref name="viewerId"/> is a send-keys viewer's (M.ORCH-T5550).</summary>
    public static bool IsSendKeys(string? viewerId)
    {
        var id = LogSafeId(viewerId);
        return id.AsSpan(id.IndexOf('/') + 1).StartsWith(SendKeysPrefix, StringComparison.Ordinal);
    }

    /// <summary>The protocol a host of <see cref="Version"/> speaks with a viewer that opened with <paramref name="viewerProtocol"/>:
    /// that one when this build speaks it, else null (the host answers with its own and closes).</summary>
    public static ushort? Negotiate(ushort viewerProtocol) => Supported.Contains(viewerProtocol) ? viewerProtocol : null;

    /// <summary>Whether a viewer that speaks <see cref="Supported"/> can talk to a host that answered Hello with
    /// <paramref name="hostProtocol"/>. Never throws: an unknown future version is <see cref="TermCompatStatus.HostTooNew"/>,
    /// shown to the user as its message instead of crashing the viewer.</summary>
    public static TermCompatibility Check(ushort hostProtocol) =>
        Supported.Contains(hostProtocol) ? new(TermCompatStatus.Compatible, hostProtocol, "")
        : hostProtocol > Supported.Max()
            ? new(TermCompatStatus.HostTooNew, hostProtocol,
                $"This session's terminal host speaks protocol {hostProtocol}, newer than this dashboard understands ({Supported.Max()}). Update the dashboard to attach; the CLI keeps running.")
            : new(TermCompatStatus.HostTooOld, hostProtocol,
                $"This session's terminal host speaks protocol {hostProtocol}, which this dashboard no longer supports. Close the session to move to the current host.");

    /// <summary>The largest frame either side accepts.</summary>
    public const int MaxPayload = 64 * 1024 * 1024;

    /// <summary>The pipe name prefix; the whole name is <c>mindattic-term-&lt;user&gt;-&lt;sessionId&gt;</c>.</summary>
    public const string PipePrefix = "mindattic-term-";

    /// <summary>The session's pipe: <c>mindattic-term-&lt;sanitized user&gt;-&lt;sanitized id&gt;</c>.</summary>
    public static string PipeName(string sessionId, string? user = null) =>
        PipePrefix + Sanitize(user ?? Environment.UserName) + "-" + Sanitize(sessionId);

    /// <summary>Letters and digits kept, anything else a dash, plus a short hash of the whole input, so a name is safe in a
    /// pipe or file name and two different ids that dash to the same text (e.g. "foo.bar" and "foo-bar") still don't collide
    /// (bughunt 2026-11-02, M.ORCH-T1423: they used to, fighting over the same pipe and sharing the same log/registry file).
    /// The hash is added only when a character was replaced (M.ORCH-T1419): text that is already safe (every generated session
    /// id, <see cref="NewSessionId"/>) keeps the exact name it always had, so a dashboard, gateway or viewer of this version still
    /// finds the registry file, pane file and pipe of a host started by an earlier one (hosts outlive a redeploy).</summary>
    public static string Sanitize(string text)
    {
        var dashed = new string(text.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
        if (text.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return dashed;
        return dashed + "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();
    }

    /// <summary>The longest viewer id kept (<see cref="LogSafeId"/>).</summary>
    public const int MaxViewerId = 64;

    /// <summary>A viewer-supplied id fit for one log line: control and format characters (newlines, escapes, bidi overrides)
    /// dropped, at most <see cref="MaxViewerId"/> characters, so a viewer can't forge or garble log lines (M.ORCH-T990).</summary>
    public static string LogSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var kept = new string(id.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not
            (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.Surrogate)).ToArray()).Trim();
        return kept.Length <= MaxViewerId ? kept : kept[..MaxViewerId];
    }

    /// <summary>A new session id: 12 random hex characters.</summary>
    public static string NewSessionId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>One frame, ready to write: the kind byte, the payload's length (u32, little-endian), then the payload.</summary>
    public static byte[] Frame(TermFrameKind kind, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[5 + payload.Length];
        buffer[0] = (byte)kind;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), (uint)payload.Length);
        payload.CopyTo(buffer.AsSpan(5));
        return buffer;
    }

    /// <summary>Reads one frame; throws <see cref="EndOfStreamException"/> when the pipe closes, <see cref="InvalidDataException"/>
    /// on a frame over <see cref="MaxPayload"/>.</summary>
    public static async Task<(TermFrameKind Kind, byte[] Payload)> ReadFrameAsync(Stream stream, CancellationToken ct = default)
    {
        var head = new byte[5];
        await stream.ReadExactlyAsync(head, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(1));
        if (length > MaxPayload) throw new InvalidDataException($"A {length}-byte frame is over the {MaxPayload}-byte limit.");
        var payload = new byte[length];
        if (length > 0) await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return ((TermFrameKind)head[0], payload);
    }

    /// <summary>A protocol 1 Hello payload: the protocol, then the viewer's columns and rows (u16 each, little-endian).</summary>
    public static byte[] Hello(ushort protocol, ushort cols, ushort rows)
    {
        var payload = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, protocol);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), cols);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), rows);
        return payload;
    }

    /// <summary>A protocol 2 viewer's Hello: <see cref="Hello(ushort, ushort, ushort)"/>, then the flags and the viewer's id. For
    /// a protocol 1 host it is the plain Hello. <paramref name="owner"/> sets <see cref="TermHelloFlags.Owner"/>.</summary>
    public static byte[] Hello(ushort protocol, ushort cols, ushort rows, bool interactive, string viewerId, bool owner = false)
    {
        if (protocol < MultiViewer) return Hello(protocol, cols, rows);
        var id = Encoding.UTF8.GetBytes(viewerId);
        var payload = new byte[7 + id.Length];
        Hello(protocol, cols, rows).CopyTo(payload, 0);
        payload[6] = (byte)((interactive ? TermHelloFlags.Interactive : TermHelloFlags.None) | (owner ? TermHelloFlags.Owner : TermHelloFlags.None));
        id.CopyTo(payload, 7);
        return payload;
    }

    /// <summary>A viewer's Hello, of any protocol; null when it is too short to be one. Without the flags byte (protocol 1, or a
    /// protocol 2 viewer that left them out) it is interactive.</summary>
    public static TermHello? ReadViewerHello(ReadOnlySpan<byte> payload)
    {
        if (ReadHello(payload) is not { } h) return null;
        var interactive = payload.Length < 7 || ((TermHelloFlags)payload[6] & TermHelloFlags.Interactive) != 0;
        var owner = payload.Length >= 7 && ((TermHelloFlags)payload[6] & TermHelloFlags.Owner) != 0;
        var id = payload.Length > 7 ? Encoding.UTF8.GetString(payload[7..]) : "";
        var screenText = payload.Length >= 7 && ((TermHelloFlags)payload[6] & TermHelloFlags.ScreenText) != 0;
        var typed = payload.Length >= 7 && ((TermHelloFlags)payload[6] & TermHelloFlags.Typed) != 0;
        var watchScreen = payload.Length >= 7 && ((TermHelloFlags)payload[6] & TermHelloFlags.WatchScreen) != 0;
        return new TermHello(h.Protocol, h.Cols, h.Rows, interactive, id, owner, screenText, typed, watchScreen);
    }

    /// <summary>A Hello payload; null when it is too short to be one.</summary>
    public static (ushort Protocol, ushort Cols, ushort Rows)? ReadHello(ReadOnlySpan<byte> payload) =>
        payload.Length < 6 ? null
            : (BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]),
               BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]));

    /// <summary>A Size or Resize payload: columns, then rows (u16 each, little-endian), with no owner byte.</summary>
    public static byte[] Size(ushort cols, ushort rows)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, cols);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), rows);
        return payload;
    }

    /// <summary>A protocol 2 Size payload: the size, and whether the viewer it goes to owns it.</summary>
    public static byte[] Size(ushort cols, ushort rows, bool owned)
    {
        var payload = new byte[5];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, cols);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), rows);
        payload[4] = owned ? (byte)1 : (byte)0;
        return payload;
    }

    /// <summary>A Size payload with its owner byte; <c>Owned</c> is null for a protocol 1 Size, which has none. Null when it is
    /// too short to be one.</summary>
    public static (ushort Cols, ushort Rows, bool? Owned)? ReadSizeOwner(ReadOnlySpan<byte> payload) =>
        ReadSize(payload) is not { } size ? null : (size.Cols, size.Rows, payload.Length >= 5 ? payload[4] != 0 : (bool?)null);

    /// <summary>A Size or Resize payload; null when it is too short to be one.</summary>
    public static (ushort Cols, ushort Rows)? ReadSize(ReadOnlySpan<byte> payload) =>
        payload.Length < 4 ? null : (BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]));

    /// <summary>A Modes payload: the mode bits as a u32, little-endian.</summary>
    public static byte[] Modes(TermModes modes)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)modes);
        return payload;
    }

    /// <summary>The mode bits in a Modes payload; <see cref="TermModes.None"/> when it is too short to hold them.</summary>
    public static TermModes ReadModes(ReadOnlySpan<byte> payload) =>
        payload.Length < 4 ? TermModes.None : (TermModes)BinaryPrimitives.ReadUInt32LittleEndian(payload);

    /// <summary>An Exit payload: the CLI's exit code as an i32, little-endian.</summary>
    public static byte[] Exit(int code)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(payload, code);
        return payload;
    }

    /// <summary>The exit code in an Exit payload; -1 when it is too short to hold one.</summary>
    public static int ReadExit(ReadOnlySpan<byte> payload) => payload.Length < 4 ? -1 : BinaryPrimitives.ReadInt32LittleEndian(payload);

    /// <summary>A Title payload: the title as UTF-8.</summary>
    public static byte[] Title(string title) => Encoding.UTF8.GetBytes(title);

    /// <summary>The title in a Title payload.</summary>
    public static string ReadTitle(ReadOnlySpan<byte> payload) => Encoding.UTF8.GetString(payload);

    /// <summary>A Replay payload: columns, rows, modes, the data's length, the data (the ring), then the VT that re-asserts modes and title.</summary>
    public static byte[] Replay(ushort cols, ushort rows, TermModes modes, ReadOnlySpan<byte> data, ReadOnlySpan<byte> reassert)
    {
        var payload = new byte[12 + data.Length + reassert.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, cols);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), rows);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), (uint)modes);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), (uint)data.Length);
        data.CopyTo(payload.AsSpan(12));
        reassert.CopyTo(payload.AsSpan(12 + data.Length));
        return payload;
    }

    /// <summary>A Replay payload; null when it is malformed.</summary>
    public static TermReplay? ReadReplay(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 12) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]);
        if (length > payload.Length - 12) return null;
        var data = payload.Slice(12, (int)length);
        return new TermReplay(BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]),
            (TermModes)BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), data.ToArray(), payload[(12 + (int)length)..].ToArray());
    }

    /// <summary>What an Input frame carries for pasted or typed <paramref name="text"/>: CRLF and LF as CR (a CLI's input is
    /// never CRLF), wrapped in <c>ESC[200~</c>/<c>ESC[201~</c> when <paramref name="bracketed"/> (the CLI turned
    /// <see cref="TermModes.BracketedPaste"/> on). M.ORCH-T868, moved here from the WPF-only RelayInput (which still has the
    /// name and delegates) so a non-WPF viewer -- <c>orchestrator clis send-keys</c> (M.ORCH-T2262) -- can reuse it too.</summary>
    public static string PastePayload(string text, bool bracketed)
    {
        if (text.Length == 0) return "";
        // A paste-end marker inside TEXT would end the bracket early and run the rest as keystrokes (M.ORCH-T2302).
        // Until none is left: one pass would let "ESC[ESC[201~201~" put a new marker together (M.ORCH-T5431).
        string before;
        do { before = text; text = text.Replace("\u001b[200~", "").Replace("\u001b[201~", ""); } while (text.Length != before.Length);
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        return bracketed ? "\u001b[200~" + text + "\u001b[201~" : text;
    }
}
