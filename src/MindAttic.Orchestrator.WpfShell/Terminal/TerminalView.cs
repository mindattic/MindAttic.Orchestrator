using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Terminal.Wpf;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

/// <summary>
/// One session's terminal (M.ORCH-T4374): Microsoft.Terminal.Wpf's <see cref="TerminalControl"/> driven by a
/// <see cref="TermStreamConnection"/> over UiHost's <c>/term</c>, in Windows Terminal's Campbell colours and Cascadia Code
/// as the old dashboard's RelayTerminal, under the line Electron's TerminalPage shows while the stream isn't open
/// (connecting, no host for the session, dropped, exited). It attaches once the renderer's window exists. Disposing it
/// drops the socket and frees the renderer's window; the session and its CLI go on.
/// </summary>
public sealed class TerminalView : UserControl, IDisposable
{
    /// <summary>Windows Terminal's default Campbell scheme, as the renderer's COLORREFs (0x00BBGGRR).</summary>
    public static readonly TerminalTheme Campbell = new()
    {
        DefaultBackground = Ref(0x0C0C0C),
        DefaultForeground = Ref(0xCCCCCC),
        DefaultSelectionBackground = Ref(0xFFFFFF),
        CursorStyle = CursorStyle.BlinkingBar,
        ColorTable =
        [
            Ref(0x0C0C0C), Ref(0xC50F1F), Ref(0x13A10E), Ref(0xC19C00), Ref(0x0037DA), Ref(0x881798), Ref(0x3A96DD), Ref(0xCCCCCC),
            Ref(0x767676), Ref(0xE74856), Ref(0x16C60C), Ref(0xF9F1A5), Ref(0x3B78FF), Ref(0xB4009E), Ref(0x61D6D6), Ref(0xF2F2F2),
        ],
    };

    private readonly TerminalControl _terminal = new() { Focusable = true, AutoResize = true };
    private readonly MaBadge _status = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 4, 8, 4) };
    private bool _loaded, _disposed;

    public TerminalView(HostConnection host, string sessionId)
    {
        Connection = new TermStreamConnection(host, sessionId);
        Connection.StateChanged += Show;
        Connection.SizeChanged += (cols, rows, owned) => _ = FollowSizeAsync(cols, rows, owned);

        AutomationProperties.SetAutomationId(_status, "TerminalStatus");
        Show(Connection.State);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_terminal, 1);
        grid.Children.Add(_status);
        grid.Children.Add(_terminal);
        Content = grid;

        // Tab and the arrows are the CLI's, and focus on this control goes on to the renderer.
        Focusable = true;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Contained);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
        GotFocus += (_, e) => { if (ReferenceEquals(e.OriginalSource, this)) _terminal.Focus(); };
        _terminal.Loaded += OnTerminalLoaded;
    }

    /// <summary>The renderer's font.</summary>
    public string FontFamilyName { get; init; } = "Cascadia Code";

    /// <summary>The renderer's font size, in points.</summary>
    public short FontPoints { get; init; } = 12;

    /// <summary>The stream: its state, and <see cref="TermStreamConnection.Reconnect"/>.</summary>
    public TermStreamConnection Connection { get; }

    /// <summary>An 0xRRGGBB colour as a Win32 COLORREF (0x00BBGGRR).</summary>
    private static uint Ref(int rgb) => (uint)(((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF));

    private void OnTerminalLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded || _disposed) return;
        _loaded = true;
        try
        {
            _terminal.SetTheme(Campbell, FontFamilyName, FontPoints);
            // Resets the renderer, then Start()s the connection; the session's replay follows.
            _terminal.Connection = Connection;
            // The renderer reported its grid before the connection existed.
            if (_terminal.Rows > 0 && _terminal.Columns > 0) Connection.Resize((uint)_terminal.Rows, (uint)_terminal.Columns);
        }
        catch (Exception ex) { Trace.TraceError("Setting up a terminal failed; contained: {0}", ex); }
    }

    private void Show(TermState state)
    {
        var text = state.Describe();
        _status.Content = text;
        AutomationProperties.SetName(_status, text ?? "");
        _status.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The host said the session's size and whether this stream owns it. Not owning it, the renderer stops sizing itself to
    /// the control and shows the session's grid, letterboxed, its own resize kept from the host; owning it, it sizes itself
    /// to the control again. The replay's size (no owner said) changes nothing. UI thread; never throws.
    /// </summary>
    private async Task FollowSizeAsync(int cols, int rows, bool? owned)
    {
        try
        {
            if (_disposed || owned is not { } own || !IsLive()) return;
            if (own)
            {
                _terminal.AutoResize = true;
                return;
            }
            Connection.SuppressResize = true;
            try
            {
                _terminal.AutoResize = false;
                if (_terminal.Rows != rows || _terminal.Columns != cols) await _terminal.ResizeAsync((uint)rows, (uint)cols, CancellationToken.None);
            }
            finally { Connection.SuppressResize = false; }
        }
        catch (Exception ex) { Trace.TraceError("Following the session's size failed; contained: {0}", ex); }
    }

    /// <summary>Whether the renderer's native window exists: calling into one that is gone is an access violation no catch contains.</summary>
    private bool IsLive() =>
        _terminal.IsLoaded && PresentationSource.FromVisual(_terminal) is not null && Hosts(_terminal).ToList() is { Count: > 0 } hosts
        && hosts.All(h => h.Handle != IntPtr.Zero);

    private static IEnumerable<HwndHost> Hosts(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is HwndHost host) yield return host;
            else foreach (var deeper in Hosts(child)) yield return deeper;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Connection.Close();
        try
        {
            if (_loaded) _terminal.Connection = null!;
            foreach (var host in Hosts(_terminal).ToList()) host.Dispose();
            Content = null;
        }
        catch (Exception ex) { Trace.TraceError("Releasing a terminal failed; contained: {0}", ex); }
    }
}
