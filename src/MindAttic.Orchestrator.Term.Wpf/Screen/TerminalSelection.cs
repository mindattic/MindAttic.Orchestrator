using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ghostty.Vt.Raw;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>
/// Mouse selection and the mouse itself for a <see cref="TerminalScreenHost"/> (M.ORCH-T3461, part of M.ORCH-T3454). A drag
/// selects cells, a double-click a word and a triple-click a line (its soft-wrapped rows too), across the scrollback: dragging
/// past the top or bottom edge scrolls on its own. The selection is kept in whole-buffer cells and drawn as a highlight over
/// the rows. <see cref="ReadSelection"/> takes it as <see cref="RelayTerminal.ReadSelection"/> does (trailing blanks trimmed,
/// wrapped rows joined, then cleared), so the dashboard's copy works; Ctrl+C or Ctrl+Shift+C with a selection copies it here
/// too instead of interrupting the CLI. While the CLI has a mouse mode on, clicks, drags and the wheel are reported to it
/// (<see cref="SendMouse"/>) and selecting takes Shift, as in Windows Terminal.
/// </summary>
public sealed class TerminalSelection
{
    /// <summary>Windows Terminal's default word delimiters, so a double-click picks what it did in the native renderer.</summary>
    public const string WordDelimiters = " /\\()\"'-.,:;<>~!@#$%^&*|+=[]{}?│";

    private static readonly TimeSpan AutoScrollInterval = TimeSpan.FromMilliseconds(50);

    private readonly TerminalScreenHost host;
    private readonly SelectionLayer layer;
    private readonly DispatcherTimer autoScroll;
    private Mode mode;
    private bool selecting;
    private bool dragged;
    private ScreenCell anchorStart, anchorEnd;
    private Point lastPoint;
    private int heldButton = -1;

    internal TerminalSelection(TerminalScreenHost host)
    {
        this.host = host;
        layer = new SelectionLayer(this);
        autoScroll = new DispatcherTimer(DispatcherPriority.Input, host.Dispatcher) { Interval = AutoScrollInterval };
        autoScroll.Tick += (_, _) => AutoScroll();
        var view = host.View;
        view.MouseDown += OnMouseDown;
        view.MouseMove += OnMouseMove;
        view.MouseUp += OnMouseUp;
        view.PreviewMouseWheel += OnPreviewMouseWheel;
        view.LostMouseCapture += (_, _) => EndDrag();
        view.PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>Sends a mouse report to the CLI; while unset, the mouse only ever selects.</summary>
    public Action<string>? SendMouse { get; set; }

    /// <summary>The selected cells, first to last, both included; null when nothing is selected.</summary>
    public (ScreenCell Start, ScreenCell End)? Range { get; private set; }

    /// <summary>The highlight, drawn over the view by the host.</summary>
    internal FrameworkElement Layer => layer;

    /// <summary>The selected text, clearing the selection (copy and cut); null when there is none or it can't be read.</summary>
    public string? ReadSelection()
    {
        Follow();
        if (Range is not { } range) return null;
        var text = host.Screen?.ReadText(range.Start, range.End) ?? VisibleText(range.Start, range.End);
        Clear();
        return text;
    }

    public void Clear()
    {
        if (Range is null) return;
        Range = null;
        Unpin();
        layer.InvalidateVisual();
    }

    /// <summary>The host drew a new frame: the highlight follows the viewport, and the text it was made on.</summary>
    internal void OnFrame()
    {
        if (Range is null) return;
        Follow();
        layer.InvalidateVisual();
    }

    /// <summary>Moves the selection (and a drag's anchor) to where its pinned text is now (M.ORCH-T3477): rows dropped off the
    /// top of a full scrollback shift every whole-buffer row up, so the stored rows alone would slide onto other text. A
    /// selection whose start fell off is cleared.</summary>
    private void Follow()
    {
        if (Range is not { } range || host.Screen is not { } screen) return;
        var (start, end) = range;
        try
        {
            if (!screen.FollowPins(ref start, ref end)) { Clear(); return; }
        }
        catch (Exception) { return; }
        if ((start, end) == range) return;
        var shift = start.Row - range.Start.Row;
        anchorStart = anchorStart with { Row = anchorStart.Row + shift };
        anchorEnd = anchorEnd with { Row = anchorEnd.Row + shift };
        Range = (start, end);
    }

    private void Unpin()
    {
        try { host.Screen?.UnpinSelection(); }
        catch (Exception) { }
    }

    private bool Reporting(MouseEventArgs e) =>
        SendMouse is not null && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 && host.Screen is { MouseTracking: true };

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var view = host.View;
        if (!view.IsKeyboardFocusWithin) view.Focus();
        if (Reporting(e))
        {
            heldButton = Button(e.ChangedButton);
            Report(GhosttyMouseAction.GHOSTTY_MOUSE_ACTION_PRESS, heldButton, e.GetPosition(view));
            view.CaptureMouse();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left || CellAt(e.GetPosition(view)) is not { } cell) return;
        mode = e.ClickCount >= 3 ? Mode.Line : e.ClickCount == 2 ? Mode.Word : Mode.Cell;
        (anchorStart, anchorEnd) = Span(cell);
        selecting = true;
        dragged = mode != Mode.Cell;
        lastPoint = e.GetPosition(view);
        if (dragged) Select(anchorStart, anchorEnd);
        else Clear();
        view.CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var view = host.View;
        if (heldButton >= 0 || (!selecting && Reporting(e)))
        {
            if (Reporting(e)) Report(GhosttyMouseAction.GHOSTTY_MOUSE_ACTION_MOTION, Math.Max(0, heldButton), e.GetPosition(view));
            return;
        }
        if (!selecting) return;
        lastPoint = e.GetPosition(view);
        Extend(lastPoint);
        var outside = lastPoint.Y < 0 || lastPoint.Y >= view.ActualHeight;
        if (outside && !autoScroll.IsEnabled) autoScroll.Start();
        else if (!outside) autoScroll.Stop();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        var view = host.View;
        if (heldButton >= 0)
        {
            if (Reporting(e)) Report(GhosttyMouseAction.GHOSTTY_MOUSE_ACTION_RELEASE, Button(e.ChangedButton), e.GetPosition(view));
            heldButton = -1;
            view.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (!selecting || e.ChangedButton != MouseButton.Left) return;
        view.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void EndDrag()
    {
        selecting = false;
        heldButton = -1;
        autoScroll.Stop();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Reporting(e)) return;
        var button = e.Delta > 0 ? GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_FOUR : GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_FIVE;
        var position = e.GetPosition(host.View);
        for (var i = Math.Max(1, Math.Abs(e.Delta) / Mouse.MouseWheelDeltaForOneLine); i > 0; i--)
            Report(GhosttyMouseAction.GHOSTTY_MOUSE_ACTION_PRESS, (int)button, position);
        e.Handled = true;
    }

    /// <summary>With a selection, Ctrl+C and Ctrl+Shift+C copy it (the native renderer's chord, M.ORCH-T867) rather than
    /// interrupt the CLI; any other key the CLI gets clears it, as typing did there.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Range is null || e.Handled) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.C && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            if (ReadSelection() is { Length: > 0 } text)
            {
                try { Clipboard.SetDataObject(text, copy: true); }
                catch (Exception) { }
            }
            e.Handled = true;
            return;
        }
        if (key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.None) return;
        Clear();
    }

    private void AutoScroll()
    {
        var view = host.View;
        var cell = view.CellSize.Height;
        if (!selecting || cell <= 0) { autoScroll.Stop(); return; }
        var beyond = lastPoint.Y < 0 ? lastPoint.Y : lastPoint.Y - view.ActualHeight;
        if (lastPoint.Y >= 0 && lastPoint.Y < view.ActualHeight) { autoScroll.Stop(); return; }
        var rows = Math.Sign(beyond) * Math.Max(1, (int)(Math.Abs(beyond) / cell));
        host.ScrollBy(rows);
        Extend(lastPoint);
    }

    private void Extend(Point point)
    {
        if (CellAt(point) is not { } cell) return;
        var (start, end) = Span(cell);
        if (!dragged)
        {
            if (cell == anchorStart) return;
            dragged = true;
        }
        Select(start < anchorStart ? start : anchorStart, end > anchorEnd ? end : anchorEnd);
    }

    private void Select(ScreenCell start, ScreenCell end)
    {
        if (Range == (start, end)) return;
        Range = (start, end);
        try { host.Screen?.PinSelection(start, end); }
        catch (Exception) { }
        layer.InvalidateVisual();
    }

    /// <summary>The cell under <paramref name="point"/>, clamped into the viewport (a drag past an edge lands on the edge row).</summary>
    private ScreenCell? CellAt(Point point)
    {
        var view = host.View;
        if (view.Frame is not { } frame || frame.Rows.Length == 0 || frame.Cols <= 0) return null;
        var size = view.CellSize;
        if (size.Width <= 0 || size.Height <= 0) return null;
        var col = Math.Clamp((int)Math.Floor(point.X / size.Width), 0, frame.Cols - 1);
        var row = Math.Clamp((int)Math.Floor(point.Y / size.Height), 0, frame.Rows.Length - 1);
        return new ScreenCell(frame.Scroll.Offset + row, col);
    }

    /// <summary>What a click on <paramref name="cell"/> covers in the current mode: the cell, its word, or its line.</summary>
    private (ScreenCell Start, ScreenCell End) Span(ScreenCell cell)
    {
        if (mode == Mode.Cell || host.View.Frame is not { } frame) return (cell, cell);
        var y = cell.Row - frame.Scroll.Offset;
        if (y < 0 || y >= frame.Rows.Length) return (cell, cell);
        if (mode == Mode.Line)
        {
            var top = y;
            while (top > 0 && frame.Rows[top - 1].Wrapped) top--;
            var bottom = y;
            while (bottom < frame.Rows.Length - 1 && frame.Rows[bottom].Wrapped) bottom++;
            return (new ScreenCell(frame.Scroll.Offset + top, 0), new ScreenCell(frame.Scroll.Offset + bottom, frame.Cols - 1));
        }
        var cells = Cells(frame.Rows[y], frame.Cols);
        var kind = Kind(cells[cell.Col]);
        var first = cell.Col;
        while (first > 0 && Kind(cells[first - 1]) == kind) first--;
        var last = cell.Col;
        while (last < cells.Length - 1 && Kind(cells[last + 1]) == kind) last++;
        return (cell with { Col = first }, cell with { Col = last });
    }

    /// <summary>0 for a blank, 1 for a delimiter, 2 for a word character; a wide character's spacer goes with it.</summary>
    private static int Kind(string cell) =>
        cell.Length == 0 ? 2 : string.IsNullOrWhiteSpace(cell) ? 0 : cell.Length == 1 && WordDelimiters.Contains(cell[0]) ? 1 : 2;

    /// <summary>A row as one string per cell (a wide character's right cell is empty).</summary>
    private static string[] Cells(ScreenRow row, int cols)
    {
        var cells = Enumerable.Repeat(" ", Math.Max(1, cols)).ToArray();
        foreach (var run in row.Runs)
        {
            var elements = run.Text.Length == run.Cells && !run.Wide
                ? run.Text.Select(c => c.ToString()).ToArray()
                : TextElements(run.Text);
            var column = run.Column;
            foreach (var element in elements)
            {
                if (column >= cells.Length) break;
                cells[column++] = element;
                if (run.Wide && column < cells.Length) cells[column++] = "";
            }
        }
        return cells;
    }

    private static string[] TextElements(string text)
    {
        var list = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext()) list.Add(e.GetTextElement());
        return [.. list];
    }

    /// <summary>The selected part of the viewport as text, for when the screen can't format it.</summary>
    private string? VisibleText(ScreenCell start, ScreenCell end)
    {
        if (host.View.Frame is not { } frame) return null;
        var text = new System.Text.StringBuilder();
        for (var y = 0; y < frame.Rows.Length; y++)
        {
            var row = frame.Scroll.Offset + y;
            if (row < start.Row || row > end.Row) continue;
            var cells = Cells(frame.Rows[y], frame.Cols);
            var from = row == start.Row ? start.Col : 0;
            var to = row == end.Row ? end.Col : cells.Length - 1;
            text.Append(string.Concat(cells[from..(Math.Min(to, cells.Length - 1) + 1)]).TrimEnd());
            if (row != end.Row && !frame.Rows[y].Wrapped) text.Append("\r\n");
        }
        return text.Length == 0 ? null : text.ToString();
    }

    private void Report(GhosttyMouseAction action, int button, Point position)
    {
        var view = host.View;
        var size = view.CellSize;
        var mods = Keyboard.Modifiers;
        var bits = ((mods & ModifierKeys.Shift) != 0 ? 1 : 0) | ((mods & ModifierKeys.Control) != 0 ? 2 : 0) | ((mods & ModifierKeys.Alt) != 0 ? 4 : 0);
        string? data;
        try
        {
            data = host.Screen?.EncodeMouse((int)action, button, bits, position.X, position.Y, view.ActualWidth, view.ActualHeight, size.Width, size.Height);
        }
        catch (Exception) { return; }
        if (data is not null) SendMouse?.Invoke(data);
    }

    private static int Button(MouseButton button) => (int)(button switch
    {
        MouseButton.Left => GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_LEFT,
        MouseButton.Right => GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_RIGHT,
        MouseButton.Middle => GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_MIDDLE,
        MouseButton.XButton1 => GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_EIGHT,
        _ => GhosttyMouseButton.GHOSTTY_MOUSE_BUTTON_NINE,
    });

    private enum Mode { Cell, Word, Line }

    /// <summary>Draws the selection's visible rows as a translucent band; it never takes the mouse.</summary>
    private sealed class SelectionLayer : FrameworkElement
    {
        private static readonly Brush Highlight = Frozen(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));

        private readonly TerminalSelection owner;

        public SelectionLayer(TerminalSelection owner)
        {
            this.owner = owner;
            IsHitTestVisible = false;
            Focusable = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var view = owner.host.View;
            if (owner.Range is not { } range || view.Frame is not { } frame) return;
            var size = view.CellSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            var offset = frame.Scroll.Offset;
            var first = Math.Max(range.Start.Row, offset);
            var last = Math.Min(range.End.Row, offset + frame.Rows.Length - 1);
            for (var row = first; row <= last; row++)
            {
                var from = row == range.Start.Row ? range.Start.Col : 0;
                var to = row == range.End.Row ? range.End.Col : frame.Cols - 1;
                if (to < from) continue;
                dc.DrawRectangle(Highlight, null, new Rect(from * size.Width, (row - offset) * size.Height, (to - from + 1) * size.Width, size.Height));
            }
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
