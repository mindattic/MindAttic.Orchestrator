namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// A screen model a <see cref="RelayConnection"/> feeds directly (M.ORCH-T3457), in place of a renderer on the UI thread: the
/// replay and the live output arrive here, in order, on the connection's reader thread. Implementations must be thread-safe
/// (a notice can also arrive from the thread typing into the connection) and cheap enough not to stall the reader.
/// </summary>
public interface IScreenSink
{
    /// <summary>Parses the CLI's output bytes (UTF-8 VT), which may end mid-sequence or mid-character.</summary>
    void Feed(ReadOnlySpan<byte> bytes);

    /// <summary>Clears the screen to its initial state, as a full reset (ESC c) would.</summary>
    void Reset();
}
