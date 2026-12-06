using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Term.Wpf.Screen;

namespace MindAttic.Orchestrator.Term.Wpf;

/// <summary>
/// A Terminals tab's headless view of a CLI hosted by its own TermHost (M.ORCH-T3464, part of M.ORCH-T3454): the same public
/// surface as <see cref="RelayTerminal"/>, so a pane can use either, but with no native renderer. A <see cref="RelayConnection"/>
/// in sink mode feeds a <see cref="TermScreen"/> on its reader thread, a <see cref="TerminalScreenHost"/> draws it in plain WPF,
/// <see cref="TerminalKeyInput"/> turns typing on the view into the CLI's input, and the host's selection copies and passes
/// mouse reports on. Paused, it stops drawing; the screen goes on parsing. Disposing it only drops the pipe: the CLI keeps
/// running in its host.
/// </summary>
public sealed class ScreenTerminal : UserControl, IDisposable, IPaneTerminal
{
    /// <summary>The grid a <see cref="RelayConnection"/> claims in its Hello before any size is asked for.</summary>
    private const int HelloCols = 120, HelloRows = 30;

    private readonly TerminalScreenHost host = new();
    private string? pipeName;
    private ushort protocol = TermProtocol.Version;
    private Func<bool>? hostAlive;
    private bool interactive = true;
    private bool disposed;
    private Func<CancellationToken, Task<Stream>>? link;
    private string? viewerId;
    private int pendingInputMaxBytes;
    private string? node;
    private TermScreen? screen;
    private TerminalKeyInput? keys;
    private Size? letterboxedAt;

    public ScreenTerminal()
    {
        Content = host;
        Focusable = true;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Contained);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
        // Focus that lands on this control itself is handed on to the view that takes the keys.
        GotFocus += (_, e) => { if (ReferenceEquals(e.OriginalSource, this)) host.View.Focus(); };
        // Focus on the view is this viewer being used: it takes the session's size, as the native renderer's focus did.
        host.View.GotKeyboardFocus += (_, _) =>
        {
            try { Connection?.TakeSize(); }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Taking the size failed; contained"); }
        };
        host.ResizeRequested += (cols, rows) => Connection?.Resize((uint)rows, (uint)cols);
        // A viewer that lost the size and nobody clicks into reclaims it once its own row grows past what it was at the loss
        // (M.ORCH-T1266, M.ORCH-T1604), as the native renderer did; a pane that only shrank or stayed put keeps fitting the
        // other viewer's grid. Every pane in the overlay is laid out, so only the shown one counts. A loss that came before
        // the first layout recorded no size: the first real one after it is the baseline, not growth.
        host.SizeChanged += (_, e) =>
        {
            if (Connection is not { OwnsSize: false } connection || letterboxedAt is not { } at) return;
            if (at.Width <= 0 || at.Height <= 0)
            {
                if (e.NewSize.Width > 0 && e.NewSize.Height > 0) letterboxedAt = e.NewSize;
                return;
            }
            if (!IsVisible || (e.NewSize.Width <= at.Width && e.NewSize.Height <= at.Height)) return;
            try { connection.TakeSize(); }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Taking the size on resize failed; contained"); }
        };
    }

    /// <summary>Kept so a pane can set it on either terminal; there is no renderer to release, and the screen's frame is small.</summary>
    public TimeSpan ReleaseHiddenAfter { get; set; }

    /// <summary>The selected text, clearing it; null when there is none.</summary>
    public string? ReadSelection() => host.Selection.ReadSelection();

    /// <summary>Keys reach the CLI through the text view, so focus on it is focus on this terminal.</summary>
    public bool IsInputSurface(DependencyObject element) => ReferenceEquals(element, host.View);

    /// <summary>The live connection; null before <see cref="Attach"/>.</summary>
    public RelayConnection? Connection { get; private set; }

    /// <summary>The host's tracked modes (bracketed paste decides how a paste is sent).</summary>
    public TermModes Modes => Connection?.Modes ?? TermModes.None;

    /// <summary>The CLI exited, with its code.</summary>
    public event Action<int>? Exited;

    /// <summary>The pipe went away for good without this tab closing it, with why.</summary>
    public event Action<string>? Detached;

    /// <summary>The pipe dropped while the host lives and is being attached again: true then, false once the live stream is back.</summary>
    public event Action<bool>? ReconnectingChanged;

    /// <summary>Who holds the keyboard changed: the text to show, "" when this viewer holds it.</summary>
    public event Action<string>? OtherTyping;

    /// <summary>Keys or a paste were dropped, not sent, because the link is down and being attached again. On the UI thread.</summary>
    public event Action? InputDropped;

    /// <summary>The session's size (cols, rows) as the host last said it (protocol 2 hosts).</summary>
    public event Action<ushort, ushort>? SessionSizeChanged;

    /// <summary>Attaches to the host serving <paramref name="pipe"/>, as <see cref="RelayTerminal.Attach"/> does.</summary>
    public void Attach(string pipe, int hostProtocol, Func<bool>? alive = null, bool interactive = true)
    {
        this.interactive = interactive;
        pipeName = pipe;
        hostAlive = alive;
        protocol = TermProtocol.Supported.Contains((ushort)hostProtocol) ? (ushort)hostProtocol : TermProtocol.Version;
        Connect();
    }

    /// <summary>Attaches over any frame stream <paramref name="connect"/> opens, as <see cref="RelayTerminal.AttachLink"/> does:
    /// a mirrored tab holds keys typed while the link is down (<paramref name="pendingInputMaxBytes"/>) and says once per
    /// outage that it is reconnecting to <paramref name="node"/>.</summary>
    public void AttachLink(string name, Func<CancellationToken, Task<Stream>> connect, int hostProtocol, Func<bool>? alive = null,
        bool interactive = true, string? viewer = null, int pendingInputMaxBytes = 0, string? node = null)
    {
        this.node = node;
        this.interactive = interactive;
        pipeName = name;
        link = connect;
        viewerId = viewer;
        this.pendingInputMaxBytes = Math.Max(0, pendingInputMaxBytes);
        hostAlive = alive;
        protocol = TermProtocol.Supported.Contains((ushort)hostProtocol) ? (ushort)hostProtocol : TermProtocol.Version;
        Connect();
    }

    /// <summary>The font size in points while this viewer owns the session's size (12 by default).</summary>
    public short FontPoints
    {
        get => host.FontPoints;
        set => host.FontPoints = Math.Clamp(value, (short)3, (short)72);
    }

    /// <summary>Whether, not owning its session's size, this viewer scales its font so the session's whole grid fits its pane
    /// (<see cref="MirrorFontFit"/>) instead of letterboxing it; true by default.</summary>
    public bool FitFontToPane
    {
        get => host.FitFontToPane;
        set => host.FitFontToPane = value;
    }

    /// <summary>Handed each chunk of the CLI's live output as it is decoded, off the UI thread; it must be cheap.</summary>
    public Action<string>? OutputTap { get; set; }

    /// <summary>Handed each piece of input this viewer sent.</summary>
    public Action<string>? InputTap { get; set; }

    /// <summary>Whether this viewer is out of sight: it draws nothing and holds its resizes, while the screen goes on parsing,
    /// so showing it again draws the latest frame at once. Kept for a connection made later. UI thread.</summary>
    public bool Paused
    {
        get => paused;
        set
        {
            paused = value;
            host.Paused = value;
            try { if (Connection is { } c) c.Paused = value; }
            catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Pausing a screen terminal failed; contained"); }
        }
    }

    private bool paused;

    private void Connect()
    {
        if (disposed || pipeName is null || Connection is not null) return;
        try
        {
            // A pane not yet laid out (a background tab) parses at the size its Hello claims until the host says otherwise.
            var (cols, rows) = host.RequestedSize;
            screen = new TermScreen(cols > 0 ? cols : HelloCols, rows > 0 ? rows : HelloRows);
            var connection = link is { } open
                ? new RelayConnection(pipeName, open, protocol, hostAlive, interactive, viewerId, pendingInputMaxBytes, node, screen)
                : new RelayConnection(pipeName, protocol, hostAlive, interactive, screen);
            connection.Exited += code => Exited?.Invoke(code);
            connection.Detached += why => { ReconnectingChanged?.Invoke(false); Detached?.Invoke(why); };
            connection.Reconnecting += _ => ReconnectingChanged?.Invoke(true);
            connection.Attached += () => ReconnectingChanged?.Invoke(false);
            connection.SizeChanged += (c, r, owned) => FollowSize(connection, c, r, owned);
            connection.OtherTyping += text => OtherTyping?.Invoke(text);
            connection.InputDropped += () => InputDropped?.Invoke();
            connection.OutputTap = text => OutputTap?.Invoke(text);
            connection.InputTap = data => InputTap?.Invoke(data);
            connection.Paused = paused;
            Connection = connection;
            // Attached to the view, not the host, so the selection's copy-before-^C handler on the view runs first.
            keys = new TerminalKeyInput(host.View, screen, connection.WriteInput, () => connection.Modes, connection.WriteReply);
            host.Selection.SendMouse = connection.WriteInput;
            connection.Start();
            host.Screen = screen;
            // The pane reported its grid before this connection existed: tell the host the real one now.
            if (host.RequestedSize is ( > 0, > 0) and var (width, height)) connection.Resize((uint)height, (uint)width);
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Setting up a screen terminal failed; contained"); }
    }

    /// <summary>The host said the session's size and whether this viewer owns it. UI thread; never throws.</summary>
    private void FollowSize(RelayConnection connection, ushort cols, ushort rows, bool owned)
    {
        try
        {
            if (disposed || !ReferenceEquals(connection, Connection) || cols == 0 || rows == 0) return;
            SessionSizeChanged?.Invoke(cols, rows);
            letterboxedAt = owned ? null : new Size(host.ActualWidth, host.ActualHeight);
            host.FollowSession(cols, rows, owned);
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Following the session's size failed; contained"); }
    }

    /// <summary>Sends <paramref name="data"/> to the CLI as typed input (keys or a paste payload).</summary>
    public void WriteInput(string data) => Connection?.WriteInput(data);

    /// <summary>Drops the pipe (the host and its CLI keep running) and frees the screen. Never throws.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { Connection?.Close(); }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Closing a relay connection failed; contained"); }
        try
        {
            keys?.Dispose();
            host.Selection.SendMouse = null;
            host.Screen = null;
            screen?.Dispose();
        }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Releasing a screen terminal failed; contained"); }
        keys = null;
        screen = null;
        OutputTap = null;
        InputTap = null;
        if (Connection is { } closed) { closed.OutputTap = null; closed.InputTap = null; }
        try { Content = null; }
        catch (Exception ex) { OrchestratorLog.For("Terminals").Error(ex, "Emptying a disposed screen terminal failed; contained"); }
    }
}
