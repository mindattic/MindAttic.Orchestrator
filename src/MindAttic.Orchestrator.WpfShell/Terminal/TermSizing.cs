using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Microsoft.Terminal.Wpf;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

/// <summary>
/// Who sizes a terminal's session, as Electron's TerminalPage.tsx (M.ORCH-T4320): while this page owns the session's size
/// the renderer fills the pane at the view's font and the page sends each new grid; while another viewer owns it (the host's
/// resize says owned false, or a replay's size isn't the one this attach asked for) the renderer is drawn at the session's
/// grid, letterboxed, in the whole point size at which that grid fits the pane (WPF's FitFontToPane), and fitted again when
/// the pane changes size. Typing takes the size back at the host, whose resize then says owned: the font comes back, the
/// renderer fills the pane again and its grid is sent. UI thread throughout; never throws.
/// </summary>
internal sealed class TermSizing(TerminalView view, TerminalControl terminal, TermStreamConnection connection)
{
    /// <summary>The smallest font a followed session is drawn in, in points.</summary>
    private const short MinFollowedPoints = 5;

    // TerminalControl.TerminalRendererSize (the grid's drawn size, in pixels) is private in Microsoft.Terminal.Wpf 1.25.
    private static readonly System.Reflection.PropertyInfo? RendererSizeProperty = typeof(TerminalControl).GetProperty(
        "TerminalRendererSize", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

    private (int Cols, int Rows)? _followed;
    private short _points;
    private int _generation;
    private bool _fitting;

    /// <summary>Themes the renderer at the view's font, as it is drawn while this page owns the size.</summary>
    public void Theme() => SetFont(view.FontPoints);

    /// <summary>The host said the session's size and whether this page owns it.</summary>
    public async Task FollowAsync(int cols, int rows, bool owned)
    {
        try
        {
            if (cols <= 0 || rows <= 0 || !view.IsLive()) return;
            var generation = ++_generation;
            if (owned)
            {
                _followed = null;
                Own();
                return;
            }
            _followed = (cols, rows);
            await FitAsync(cols, rows, generation);
        }
        catch (Exception ex) { Trace.TraceError("Following the session's size failed; contained: {0}", ex); }
    }

    /// <summary>The pane changed size: while another viewer owns the session's size, its grid is fitted to the pane again.</summary>
    public async Task PaneResizedAsync()
    {
        try
        {
            if (_fitting || _followed is not { } theirs || !view.IsLive()) return;
            await FitAsync(theirs.Cols, theirs.Rows, _generation);
        }
        catch (Exception ex) { Trace.TraceError("Refitting the session's size failed; contained: {0}", ex); }
    }

    /// <summary>Back to the view's font, filling the pane, and the pane's grid sent as the session's size.</summary>
    private void Own()
    {
        if (_points != view.FontPoints) SetFont(view.FontPoints);
        terminal.AutoResize = true;
        var (rows, cols) = terminal.TriggerResize(new Size(terminal.ActualWidth, terminal.ActualHeight));
        if (rows > 0 && cols > 0) connection.Resize((uint)rows, (uint)cols);
    }

    /// <summary>
    /// Draws the session's <paramref name="cols"/> by <paramref name="rows"/> grid at the font that fits the pane: a cell is
    /// measured from the renderer's drawn size at the font it has, the font scaled by how far the grid misses the pane (as
    /// termRules.followedFontPx), and the renderer sized to the grid with its resize kept from the host. Rounding can leave
    /// it a little over the pane, so up to three more passes each take a point off while it overflows.
    /// </summary>
    private async Task FitAsync(int cols, int rows, int generation)
    {
        _fitting = true;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(terminal);
            var paneWidth = Math.Max(0, terminal.ActualWidth - SystemParameters.VerticalScrollBarWidth);
            var paneHeight = terminal.ActualHeight;
            var drawn = RendererSize();
            var points = _points;
            if (!drawn.IsEmpty && terminal.Columns > 0 && terminal.Rows > 0 && paneWidth > 0 && paneHeight > 0)
            {
                var cellWidth = drawn.Width / dpi.DpiScaleX / terminal.Columns;
                var cellHeight = drawn.Height / dpi.DpiScaleY / terminal.Rows;
                if (cellWidth > 0 && cellHeight > 0)
                {
                    var scale = Math.Min(paneWidth / cellWidth / cols, paneHeight / cellHeight / rows);
                    points = (short)Math.Clamp((int)Math.Floor(_points * scale), MinFollowedPoints, view.FontPoints);
                }
            }
            await ApplyAsync(points, cols, rows);
            for (var pass = 0; pass < 3 && generation == _generation && _followed is not null && _points > MinFollowedPoints && view.IsLive(); pass++)
            {
                drawn = RendererSize();
                if (drawn.IsEmpty || (drawn.Width / dpi.DpiScaleX <= paneWidth + 0.5 && drawn.Height / dpi.DpiScaleY <= paneHeight + 0.5)) break;
                await ApplyAsync((short)(_points - 1), cols, rows);
            }
            // Owning the size again while this fit was under way: that resize won.
            if (generation != _generation && _followed is null) Own();
        }
        finally { _fitting = false; }
    }

    private async Task ApplyAsync(short points, int cols, int rows)
    {
        connection.SuppressResize = true;
        try
        {
            terminal.AutoResize = false;
            if (points != _points) SetFont(points);
            if (terminal.Rows != rows || terminal.Columns != cols) await terminal.ResizeAsync((uint)rows, (uint)cols, CancellationToken.None);
        }
        finally { connection.SuppressResize = false; }
    }

    private void SetFont(short points)
    {
        _points = points;
        terminal.SetTheme(TerminalView.Campbell, view.FontFamilyName, points);
    }

    private Size RendererSize()
    {
        try { return RendererSizeProperty?.GetValue(terminal) is Size size ? size : Size.Empty; }
        catch { return Size.Empty; }
    }
}
