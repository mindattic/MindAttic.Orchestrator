using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// A headless view of a CLI hosted by its own TermHost (M.ORCH-T3330): what a dashboard pane keeps when the CLI is shown in its
/// own TermViewer window instead of a tab. It holds a watch-only <see cref="RelayConnection"/>, paused for good and bound to no
/// renderer, so it draws nothing and the dashboard holds no native terminal window for it: only the exit, the detach, the
/// reconnects and the live output (<see cref="OutputTap"/>, which the usage scanner reads) reach the pane. Watch-only, it never
/// sends keys or takes the session's size, so it needs a host that serves several viewers (<see cref="TermProtocol.MultiViewer"/>).
/// Disposing it only drops the pipe: the CLI keeps running in its host.
/// </summary>
public sealed class RelayTap : IDisposable
{
    private bool disposed;

    /// <summary>Whether a host speaking <paramref name="hostProtocol"/> can be tapped: one that serves several viewers, so a watch-only
    /// viewer is never the one whose size the CLI takes.</summary>
    public static bool Supports(int hostProtocol) => hostProtocol >= TermProtocol.MultiViewer && TermProtocol.Supported.Contains((ushort)hostProtocol);

    /// <summary>The connection to the host's pipe; null before <see cref="Attach"/>.</summary>
    public RelayConnection? Connection { get; private set; }

    /// <summary>The host's tracked modes.</summary>
    public TermModes Modes => Connection?.Modes ?? TermModes.None;

    /// <summary>The CLI exited with this code. On the UI thread.</summary>
    public event Action<int>? Exited;

    /// <summary>The pipe is gone for good (<see cref="RelayConnection.Detached"/>), with why. On the UI thread.</summary>
    public event Action<string>? Detached;

    /// <summary>The link dropped while the host lives (true) or an attach reached the live stream again (false). On the UI thread.</summary>
    public event Action<bool>? ReconnectingChanged;

    /// <summary>Handed each chunk of live output, on the reader's thread (M.ORCH-T1118). It must be cheap.</summary>
    public Action<string>? OutputTap { get; set; }

    /// <summary>Attaches to the host serving <paramref name="pipe"/> (protocol <paramref name="hostProtocol"/>), watch-only and
    /// paused. Called once, on the UI thread: the connection's events are posted to the context captured here.</summary>
    public void Attach(string pipe, int hostProtocol, Func<bool>? alive = null) =>
        AttachLink(pipe, ct => RelayConnection.ConnectPipeAsync(pipe, ct), hostProtocol, alive);

    /// <summary>Attaches over <paramref name="connect"/> instead of this machine's pipe (a fake host in tests, or another link).</summary>
    public void AttachLink(string name, Func<CancellationToken, Task<System.IO.Stream>> connect, int hostProtocol, Func<bool>? alive = null)
    {
        if (disposed || Connection is not null) return;
        var protocol = TermProtocol.Supported.Contains((ushort)hostProtocol) ? (ushort)hostProtocol : TermProtocol.Version;
        var connection = new RelayConnection(name, connect, protocol, alive, interactive: false);
        // Paused before it starts, and never shown: its output is read and tapped, never drawn.
        connection.Paused = true;
        connection.Exited += code => Exited?.Invoke(code);
        connection.Detached += why => { ReconnectingChanged?.Invoke(false); Detached?.Invoke(why); };
        connection.Reconnecting += _ => ReconnectingChanged?.Invoke(true);
        connection.Attached += () => ReconnectingChanged?.Invoke(false);
        connection.OutputTap = text => OutputTap?.Invoke(text);
        Connection = connection;
        connection.Start();
    }

    /// <summary>Drops the pipe; the host keeps running. Never throws.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        OutputTap = null;
        if (Connection is not { } connection) return;
        connection.OutputTap = null;
        try { connection.Close(); }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Closing a relay tap failed; contained"); }
    }
}
