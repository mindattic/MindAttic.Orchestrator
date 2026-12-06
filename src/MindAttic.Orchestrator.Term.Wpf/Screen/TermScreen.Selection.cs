using System.Text;
using Ghostty.Vt;
using Ghostty.Vt.Raw;
using MindAttic.Orchestrator.Term.Vt;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>A cell in the whole buffer: <paramref name="Row"/> counts from the top of the scrollback (a frame's
/// <see cref="ScreenScroll.Offset"/> plus its viewport row), so a selection stays put while the viewport scrolls.</summary>
public readonly record struct ScreenCell(int Row, int Col) : IComparable<ScreenCell>
{
    public int CompareTo(ScreenCell other) => Row != other.Row ? Row.CompareTo(other.Row) : Col.CompareTo(other.Col);

    public static bool operator <(ScreenCell a, ScreenCell b) => a.CompareTo(b) < 0;

    public static bool operator >(ScreenCell a, ScreenCell b) => a.CompareTo(b) > 0;
}

/// <summary>Text and mouse reports for the view's selection and mouse (M.ORCH-T3461).</summary>
public sealed partial class TermScreen
{
    private MouseEncoder? mouseEncoder;
    private IntPtr terminalHandle;
    private IntPtr pinStart, pinEnd;

    /// <summary>Whether the CLI turned a mouse mode on, so clicks, drags and the wheel are its, not the view's selection.</summary>
    public bool MouseTracking
    {
        get { lock (gate) return !disposed && terminal.MouseTracking; }
    }

    /// <summary>The bytes reporting one mouse event in the encoding the CLI asked for (ghostty's MouseEncoder), or null when it
    /// asked for none or this event isn't one it wants. Positions and sizes are in the view's pixels.</summary>
    public string? EncodeMouse(int action, int button, int mods, double x, double y, double width, double height, double cellWidth, double cellHeight)
    {
        lock (gate)
        {
            if (disposed || !terminal.MouseTracking) return null;
            var encoder = mouseEncoder ??= new MouseEncoder();
            encoder.ConfigureFromTerminal(terminal);
            encoder.SetSize(Px(width), Px(height), Math.Max(1, Px(cellWidth)), Math.Max(1, Px(cellHeight)), 0, 0, 0, 0);
            using var mouse = new MouseEvent { Action = action, Button = button, Modifiers = mods, X = (float)x, Y = (float)y };
            var bytes = encoder.Encode(mouse);
            return bytes.IsEmpty ? null : Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>The text from <paramref name="start"/> to <paramref name="end"/> (both cells included, scrollback too) as
    /// ghostty's plain formatter gives it: trailing blanks trimmed, soft-wrapped rows joined, line breaks as CRLF like the
    /// native renderer's copy. Null when it can't be read.</summary>
    public unsafe string? ReadText(ScreenCell start, ScreenCell end)
    {
        if (end < start) (start, end) = (end, start);
        lock (gate)
        {
            if (disposed) return null;
            if (terminalHandle == IntPtr.Zero) terminalHandle = GhosttyScrollback.NativeHandle(terminal);
            if (terminalHandle == IntPtr.Zero) return null;
            var selection = new GhosttySelection { size = (nuint)sizeof(GhosttySelection) };
            if (!GridRef(start, &selection.start) || !GridRef(end, &selection.end)) return null;
            var options = new GhosttyTerminalSelectionFormatOptions
            {
                size = (nuint)sizeof(GhosttyTerminalSelectionFormatOptions),
                emit = GhosttyFormatterFormat.GHOSTTY_FORMATTER_FORMAT_PLAIN,
                unwrap = 1,
                trim = 1,
                selection = &selection,
            };
            var length = 16 * 1024;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var buffer = new byte[length];
                nuint written = 0;
                GhosttyResult result;
                fixed (byte* b = buffer)
                    result = GhosttyVtNative.ghostty_terminal_selection_format_buf(terminalHandle, options, b, (nuint)buffer.Length, &written);
                if (result == GhosttyResult.GHOSTTY_SUCCESS)
                    return Encoding.UTF8.GetString(buffer, 0, (int)written).ReplaceLineEndings("\r\n");
                if (result != GhosttyResult.GHOSTTY_OUT_OF_SPACE) return null;
                length = Math.Max(length * 4, (int)written + 1);
            }
            return null;
        }
    }

    /// <summary>Pins the selection's ends to their cells with ghostty's tracked grid refs (M.ORCH-T3477), so they follow the
    /// text as the scrollback cap drops its oldest rows or a resize reflows it; <see cref="PinnedSelection"/> reads where they
    /// are now.</summary>
    public unsafe void PinSelection(ScreenCell start, ScreenCell end)
    {
        if (end < start) (start, end) = (end, start);
        lock (gate)
        {
            if (disposed) return;
            if (terminalHandle == IntPtr.Zero) terminalHandle = GhosttyScrollback.NativeHandle(terminal);
            if (terminalHandle == IntPtr.Zero || !Track(ref pinStart, start) || !Track(ref pinEnd, end)) FreePins();
        }
    }

    public void UnpinSelection()
    {
        lock (gate) FreePins();
    }

    /// <summary>Moves <paramref name="start"/> and <paramref name="end"/> to where the pinned selection's cells are now (left as
    /// they are when nothing is pinned); false when its text fell off the top of the scrollback.</summary>
    public bool FollowPins(ref ScreenCell start, ref ScreenCell end)
    {
        lock (gate)
        {
            if (disposed || pinStart == IntPtr.Zero || pinEnd == IntPtr.Zero) return true;
            if (!Pinned(pinStart, out var first) || !Pinned(pinEnd, out var last)) return false;
            (start, end) = (first, last);
            return true;
        }
    }

    private unsafe bool Track(ref IntPtr pin, ScreenCell cell)
    {
        var point = ScreenPoint(cell);
        if (pin != IntPtr.Zero)
            return GhosttyVtNative.ghostty_tracked_grid_ref_set((GhosttyTrackedGridRefImpl*)pin, terminalHandle, point) == GhosttyResult.GHOSTTY_SUCCESS;
        GhosttyTrackedGridRefImpl* tracked = null;
        if (GhosttyVtNative.ghostty_terminal_grid_ref_track(terminalHandle, point, &tracked) != GhosttyResult.GHOSTTY_SUCCESS) return false;
        pin = (IntPtr)tracked;
        return true;
    }

    private static unsafe bool Pinned(IntPtr pin, out ScreenCell cell)
    {
        cell = default;
        var tracked = (GhosttyTrackedGridRefImpl*)pin;
        if (tracked == null || GhosttyVtNative.ghostty_tracked_grid_ref_has_value(tracked) == 0) return false;
        GhosttyPointCoordinate point;
        if (GhosttyVtNative.ghostty_tracked_grid_ref_point(tracked, GhosttyPointTag.GHOSTTY_POINT_TAG_SCREEN, &point) != GhosttyResult.GHOSTTY_SUCCESS)
            return false;
        cell = new ScreenCell((int)point.y, point.x);
        return true;
    }

    private unsafe void FreePins()
    {
        if (pinStart != IntPtr.Zero) GhosttyVtNative.ghostty_tracked_grid_ref_free((GhosttyTrackedGridRefImpl*)pinStart);
        if (pinEnd != IntPtr.Zero) GhosttyVtNative.ghostty_tracked_grid_ref_free((GhosttyTrackedGridRefImpl*)pinEnd);
        pinStart = pinEnd = IntPtr.Zero;
    }

    private GhosttyPoint ScreenPoint(ScreenCell cell)
    {
        var point = new GhosttyPoint { tag = GhosttyPointTag.GHOSTTY_POINT_TAG_SCREEN };
        point.value.coordinate = new GhosttyPointCoordinate
        {
            x = (ushort)Math.Clamp(cell.Col, 0, Math.Max(0, terminal.Cols - 1)),
            y = (uint)Math.Max(0, cell.Row),
        };
        return point;
    }

    private unsafe bool GridRef(ScreenCell cell, GhosttyGridRef* gridRef)
    {
        gridRef->size = (nuint)sizeof(GhosttyGridRef);
        return GhosttyVtNative.ghostty_terminal_grid_ref(terminalHandle, ScreenPoint(cell), gridRef) == GhosttyResult.GHOSTTY_SUCCESS;
    }

    private static int Px(double value) => (int)Math.Round(Math.Max(0, value));
}
