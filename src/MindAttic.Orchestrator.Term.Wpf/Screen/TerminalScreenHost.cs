using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>
/// Paces, scrolls and sizes a <see cref="TerminalTextView"/> over a <see cref="TermScreen"/> (M.ORCH-T3459). A render tick near
/// <see cref="FrameInterval"/> snapshots the screen only when its <see cref="TermScreen.Version"/> moved, and runs only while
/// this element is visible, loaded and not <see cref="Paused"/>, so a hidden tab costs the UI thread nothing (the screen keeps
/// parsing). The mouse wheel and a slim scroll bar move the screen's viewport; new output brings it back to the bottom only
/// when it was already there. The pane's pixel size, over the view's cell size, is the grid: owning the session's size it
/// resizes the screen and raises <see cref="ResizeRequested"/>; not owning it, it shows the session's grid, its font fitted to
/// the pane (<see cref="MirrorFontFit"/>) or letterboxed.
/// </summary>
public sealed class TerminalScreenHost : FrameworkElement
{
    /// <summary>The slim scroll bar's width, kept clear of the grid, in device-independent pixels.</summary>
    public const double ScrollBarWidth = 8;

    private readonly ScrollBar scrollBar;
    private readonly DispatcherTimer tick;
    private TermScreen? screen;
    private long shownVersion = -1;
    private bool following = true;
    private bool paused;
    private bool ownsSize = true;
    private int sessionCols, sessionRows;
    private short fontPoints = RelayTerminal.FontSizePoints;
    private Color lastBackground = Colors.Black;

    public TerminalScreenHost()
    {
        View = new TerminalTextView();
        scrollBar = new ScrollBar
        {
            Orientation = Orientation.Vertical,
            Width = ScrollBarWidth,
            MinWidth = 0,
            Minimum = 0,
            Visibility = Visibility.Collapsed,
            Opacity = 0.6,
        };
        scrollBar.Scroll += OnScrollBarScroll;
        Selection = new TerminalSelection(this);
        foreach (var child in new FrameworkElement[] { View, Selection.Layer, scrollBar })
        {
            AddVisualChild(child);
            AddLogicalChild(child);
        }
        tick = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = FrameInterval };
        tick.Tick += (_, _) => Pull();
        SnapsToDevicePixels = true;
        Focusable = false;
        IsVisibleChanged += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => tick.Stop();
        SizeChanged += (_, _) => UpdateGrid();
    }

    /// <summary>How often a visible host looks at its screen's version; ~60 Hz by default. Read as each host is made.</summary>
    public static TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(16);

    /// <summary>The element that draws the frames.</summary>
    public TerminalTextView View { get; }

    /// <summary>The mouse selection over the view and the CLI's mouse reports (M.ORCH-T3461).</summary>
    public TerminalSelection Selection { get; }

    /// <summary>The screen shown; setting it draws it from scratch at the next tick and sizes it to the pane. UI thread.</summary>
    public TermScreen? Screen
    {
        get => screen;
        set
        {
            if (ReferenceEquals(value, screen)) return;
            screen = value;
            shownVersion = -1;
            following = true;
            Refresh();
        }
    }

    /// <summary>Whether drawing stops (the tab is out of sight); the screen goes on parsing, and the latest frame is drawn
    /// once it is unpaused.</summary>
    public bool Paused
    {
        get => paused;
        set
        {
            if (value == paused) return;
            paused = value;
            Refresh();
        }
    }

    /// <summary>The font size in points the view uses while it owns the session's size (a fitted mirror may draw smaller or
    /// larger, within <see cref="RelayTerminal.MirrorFontRange"/>).</summary>
    public short FontPoints
    {
        get => fontPoints;
        set
        {
            if (value <= 0 || value == fontPoints) return;
            fontPoints = value;
            if (ownsSize || !FitFontToPane) View.FontPoints = value;
            UpdateGrid();
        }
    }

    /// <summary>Whether, not owning the session's size, the font is scaled so the session's whole grid fits the pane
    /// (<see cref="MirrorFontFit"/>) instead of letterboxing it; true by default, as on <see cref="RelayTerminal"/>.</summary>
    public bool FitFontToPane { get; set; } = true;

    /// <summary>Whether this view sizes the session; until told otherwise (<see cref="FollowSession"/>) it does.</summary>
    public bool OwnsSize => ownsSize;

    /// <summary>The pane's grid (cols, rows) changed while this view owns the session's size: the screen is already resized,
    /// the owner tells the host. UI thread.</summary>
    public event Action<int, int>? ResizeRequested;

    /// <summary>The (cols, rows) last requested, or (0, 0) before the first.</summary>
    public (int Cols, int Rows) RequestedSize { get; private set; }

    /// <summary>
    /// The host said the session's size and whether this view owns it (<see cref="RelayConnection.SizeChanged"/>). Owning it,
    /// the view goes back to <see cref="FontPoints"/> and sizes the session to the pane again; not owning it, the screen takes
    /// the session's grid and the view fits its font to the pane, or letterboxes it. UI thread.
    /// </summary>
    public void FollowSession(int cols, int rows, bool owned)
    {
        if (cols <= 0 || rows <= 0) return;
        sessionCols = cols;
        sessionRows = rows;
        ownsSize = owned;
        if (owned)
        {
            View.FontPoints = fontPoints;
            RequestedSize = default;
        }
        // The screen parses at the session's grid even while hidden; a drawn, owning view then sizes it to the pane below.
        screen?.Resize(cols, rows);
        UpdateGrid();
    }

    private bool Drawing => screen is not null && !paused && IsVisible && IsLoaded;

    private void Refresh()
    {
        if (Drawing)
        {
            UpdateGrid();
            Pull();
            if (!tick.IsEnabled) tick.Start();
        }
        else tick.Stop();
    }

    /// <summary>One tick: a frame is taken only when the screen's version moved since the one shown.</summary>
    private void Pull()
    {
        var s = screen;
        if (s is null || !Drawing) return;
        var version = s.Version;
        if (version == shownVersion) return;
        ScreenFrame frame;
        try { frame = s.Snapshot(); }
        catch (ObjectDisposedException) { tick.Stop(); return; }
        if (following && !frame.Scroll.AtBottom)
        {
            // Output arrived while the viewport sat at the bottom: it stays with the newest rows.
            s.ScrollViewportToBottom();
            frame = s.Snapshot();
        }
        shownVersion = frame.Version;
        var background = frame.Background;
        View.Show(frame);
        Selection.OnFrame();
        ShowScroll(frame.Scroll);
        if (lastBackground != background)
        {
            lastBackground = background;
            InvalidateVisual();
        }
    }

    private void ShowScroll(ScreenScroll scroll)
    {
        var max = Math.Max(0, scroll.Total - scroll.Length);
        scrollBar.Visibility = max > 0 ? Visibility.Visible : Visibility.Collapsed;
        scrollBar.Maximum = max;
        scrollBar.ViewportSize = scroll.Length;
        scrollBar.LargeChange = Math.Max(1, scroll.Length - 1);
        scrollBar.SmallChange = 1;
        scrollBar.Value = Math.Min(max, scroll.Offset);
    }

    /// <summary>Moves the viewport <paramref name="delta"/> rows (negative is up) and draws it at once.</summary>
    internal void ScrollBy(int delta)
    {
        var s = screen;
        if (s is null || delta == 0) return;
        s.ScrollViewport(delta);
        AfterUserScroll(s);
    }

    private void AfterUserScroll(TermScreen s)
    {
        try { following = s.Snapshot().Scroll.AtBottom; }
        catch (ObjectDisposedException) { return; }
        Pull();
    }

    private void OnScrollBarScroll(object sender, ScrollEventArgs e)
    {
        var s = screen;
        if (s is null) return;
        switch (e.ScrollEventType)
        {
            case ScrollEventType.First:
                s.ScrollViewportToTop();
                AfterUserScroll(s);
                break;
            case ScrollEventType.Last:
                s.ScrollViewportToBottom();
                AfterUserScroll(s);
                break;
            default:
                var offset = View.Frame?.Scroll.Offset ?? 0;
                ScrollBy((int)Math.Round(e.NewValue) - offset);
                break;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Handled || screen is null) return;
        var lines = SystemParameters.WheelScrollLines;
        var rows = lines < 0 ? Math.Max(1, (View.Frame?.Rows.Length ?? 1) - 1) : Math.Max(1, lines);
        ScrollBy(-Math.Sign(e.Delta) * rows * Math.Max(1, Math.Abs(e.Delta) / Mouse.MouseWheelDeltaForOneLine));
        e.Handled = true;
    }

    /// <summary>Turns the pane's size into the grid: owning the session's size, resizes the screen to it and asks for it;
    /// not owning it, fits the font so the session's grid shows whole (or leaves it letterboxed).</summary>
    private void UpdateGrid()
    {
        var s = screen;
        if (s is null || !Drawing) return;
        var paneWidth = Math.Max(0, ActualWidth - ScrollBarWidth);
        var paneHeight = ActualHeight;
        if (paneWidth <= 0 || paneHeight <= 0) return;
        if (ownsSize)
        {
            var cell = View.CellSize;
            if (cell.Width <= 0 || cell.Height <= 0) return;
            var cols = Math.Max(1, (int)Math.Floor(paneWidth / cell.Width));
            var rows = Math.Max(1, (int)Math.Floor(paneHeight / cell.Height));
            if ((cols, rows) == RequestedSize) return;
            RequestedSize = (cols, rows);
            s.Resize(cols, rows);
            ResizeRequested?.Invoke(cols, rows);
            return;
        }
        if (!FitFontToPane || sessionCols <= 0 || sessionRows <= 0) return;
        var (min, max) = RelayTerminal.MirrorFontRange;
        var current = View.CellSize;
        var points = MirrorFontFit.Fit(paneWidth, paneHeight, current.Width, current.Height, View.FontPoints, sessionCols, sessionRows, min, max);
        View.FontPoints = points;
        // Rounding can leave the grid a hair over the pane: shrink a point at a time while it overflows.
        var floor = Math.Max((short)1, Math.Min(min, max));
        while (View.FontPoints > floor)
        {
            var cell = View.CellSize;
            if (sessionCols * cell.Width <= paneWidth + 0.5 && sessionRows * cell.Height <= paneHeight + 0.5) break;
            View.FontPoints = (short)(View.FontPoints - 1);
        }
    }

    protected override int VisualChildrenCount => 3;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => View,
        1 => Selection.Layer,
        2 => scrollBar,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    protected override IEnumerator LogicalChildren => new FrameworkElement[] { View, Selection.Layer, scrollBar }.GetEnumerator();

    protected override Size MeasureOverride(Size availableSize)
    {
        View.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        scrollBar.Measure(new Size(ScrollBarWidth, double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height));
        var width = double.IsInfinity(availableSize.Width) ? View.DesiredSize.Width + ScrollBarWidth : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? View.DesiredSize.Height : availableSize.Height;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The grid sits top-left; what the pane has past it (a letterboxed mirror) is the screen's background.
        View.Arrange(new Rect(new Point(0, 0), View.DesiredSize));
        Selection.Layer.Arrange(new Rect(new Point(0, 0), View.DesiredSize));
        scrollBar.Arrange(new Rect(Math.Max(0, finalSize.Width - ScrollBarWidth), 0, ScrollBarWidth, finalSize.Height));
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = new SolidColorBrush(lastBackground);
        brush.Freeze();
        dc.DrawRectangle(brush, null, new Rect(RenderSize));
    }
}
