using System.Collections.Immutable;
using System.Text;
using System.Windows.Media;
using Ghostty.Vt;
using Ghostty.Vt.Enums;
using Ghostty.Vt.Raw;
using Ghostty.Vt.Types;
using MindAttic.Orchestrator.Term.Vt;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>
/// The headless tab view's screen model (M.ORCH-T3456, part of M.ORCH-T3454): a libghostty-vt terminal, the same pinned
/// DeBlasis.GhosttyVt bindings TermHost's <c>HeadlessScreen</c> uses, fed the CLI's output on the connection's reader thread
/// and read by the view through <see cref="Snapshot"/>. Every call takes one lock, so feeding, resizing, scrolling and
/// snapshotting may come from any threads; none of them touches the UI thread. Colours resolve through
/// <see cref="TerminalThemes.Campbell"/>, so it looks like the native renderer did. Any call may throw (a missing native library
/// above all); the owner contains it.
/// </summary>
public sealed partial class TermScreen : IScreenSink, IDisposable
{
    private readonly object gate = new();
    private readonly Terminal terminal;
    private readonly RenderState render;
    private readonly IntPtr renderHandle;
    private readonly ColorRgb[] palette;
    private readonly List<byte[]> replies = [];
    private ScreenFrame? frame;
    private long version;
    private bool disposed;

    public TermScreen(int cols, int rows, int scrollbackLines = GhosttyScrollback.DefaultLines)
    {
        terminal = new Terminal(Math.Max(1, cols), Math.Max(1, rows), o =>
        {
            // Called inside VTWrite, under the lock: kept, and raised once the lock is let go.
            o.OnWritePty = data => replies.Add(data.ToArray());
            o.OnDeviceAttributes = () => WindowsTerminalAttributes;
        });
        try
        {
            ScrollbackLines = GhosttyScrollback.SetCaps(terminal, GhosttyScrollback.NativeHandle(terminal), scrollbackLines);
            palette = CampbellPalette(terminal.ColorPaletteDefault);
            ApplyTheme();
            render = new RenderState();
            renderHandle = GhosttyScrollback.NativeHandle(render);
        }
        catch
        {
            terminal.Dispose();
            throw;
        }
    }

    /// <summary>The CLI's answers to its own queries (cursor position, device attributes, mode reports), in the order it
    /// asked, for the view to send back as the native renderer did. Raised on the thread that fed the query, outside the lock.</summary>
    public event Action<byte[]>? Reply;

    /// <summary>The line cap in force (see <see cref="GhosttyScrollback.SetCaps"/>).</summary>
    public int ScrollbackLines { get; }

    /// <summary>Goes up with every change the next <see cref="Snapshot"/> would show; read without the lock, so a view can
    /// skip snapshotting while it stands still.</summary>
    public long Version => Interlocked.Read(ref version);

    public int Cols { get { lock (gate) return terminal.Cols; } }

    public int Rows { get { lock (gate) return terminal.Rows; } }

    public void Feed(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty) return;
        lock (gate)
        {
            if (disposed) return;
            terminal.VTWrite(chunk);
            Changed();
        }
        RaiseReplies();
    }

    public void Resize(int cols, int rows)
    {
        lock (gate)
        {
            if (disposed || cols <= 0 || rows <= 0 || (cols == terminal.Cols && rows == terminal.Rows)) return;
            terminal.Resize(cols, rows);
            Changed();
        }
        RaiseReplies();
    }

    /// <summary>A full reset (what <c>ESC c</c> does): screen, scrollback, modes and pen back to a fresh terminal's.</summary>
    public void Reset()
    {
        lock (gate)
        {
            if (disposed) return;
            terminal.Reset();
            ApplyTheme();
            Changed();
        }
        RaiseReplies();
    }

    /// <summary>Moves the viewport <paramref name="delta"/> rows (negative is up, into the scrollback).</summary>
    public void ScrollViewport(int delta)
    {
        if (delta == 0) return;
        lock (gate)
        {
            if (disposed) return;
            terminal.ScrollViewportBy(delta);
            Changed();
        }
    }

    public void ScrollViewportToTop()
    {
        lock (gate)
        {
            if (disposed) return;
            terminal.ScrollViewportToTop();
            Changed();
        }
    }

    public void ScrollViewportToBottom()
    {
        lock (gate)
        {
            if (disposed) return;
            terminal.ScrollViewportToBottom();
            Changed();
        }
    }

    /// <summary>
    /// The viewport as it is now. Nothing is rebuilt while <see cref="Version"/> stands still; otherwise only the rows the
    /// render state marks dirty are read again, the rest carried over from the previous frame as the same objects.
    /// </summary>
    public ScreenFrame Snapshot()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (frame is not null && frame.Version == version) return frame;

            render.Update(terminal);
            var colors = render.Colors;
            var fg = colors.Foreground;
            var bg = colors.Background;
            var cols = terminal.Cols;
            var count = terminal.Rows;
            var previous = frame;
            var full = previous is null || render.Dirty == RenderStateDirty.Full || previous.Cols != cols || previous.Rows.Length != count;

            var rows = ImmutableArray.CreateBuilder<ScreenRow>(count);
            foreach (var row in render.Rows)
            {
                var y = rows.Count;
                if (y >= count) break;
                rows.Add(!full && !row.Dirty ? previous!.Rows[y] : BuildRow(row, fg, bg));
            }
            while (rows.Count < count) rows.Add(BlankRow(cols, fg, bg));
            ClearDirty();

            var scrollbar = terminal.Scrollbar;
            var cursor = new ScreenCursor(
                render.CursorViewportX,
                render.CursorViewportY,
                render.CursorVisible && render.CursorViewportHasValue,
                render.CursorStyle,
                render.CursorBlinking);
            frame = new ScreenFrame(
                version,
                cols,
                rows.MoveToImmutable(),
                cursor,
                new ScreenScroll(scrollbar.ScrollbackHeight + scrollbar.ViewportHeight, scrollbar.Offset, scrollbar.ViewportHeight),
                ToColor(fg),
                ToColor(bg));
            return frame;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            frame = null;
            FreePins();
            render.Dispose();
            terminal.Dispose();
        }
    }

    private void Changed() => Interlocked.Increment(ref version);

    private void RaiseReplies()
    {
        byte[][] pending;
        lock (gate)
        {
            if (replies.Count == 0) return;
            pending = [.. replies];
            replies.Clear();
        }
        foreach (var reply in pending) Reply?.Invoke(reply);
    }

    /// <summary>Campbell's default colours and first 16 palette entries, libghostty-vt's own 256-colour cube and greys after.</summary>
    private void ApplyTheme()
    {
        terminal.SetColorPalette(palette);
        terminal.SetForegroundColor(FromColorRef(TerminalThemes.Campbell.DefaultForeground));
        terminal.SetBackgroundColor(FromColorRef(TerminalThemes.Campbell.DefaultBackground));
    }

    private static ColorRgb[] CampbellPalette(ColorRgb[] defaults)
    {
        var result = new ColorRgb[256];
        Array.Copy(defaults, result, Math.Min(defaults.Length, result.Length));
        var table = TerminalThemes.Campbell.ColorTable;
        for (var i = 0; i < table.Length && i < result.Length; i++) result[i] = FromColorRef(table[i]);
        return result;
    }

    /// <summary>A Win32 COLORREF (0x00BBGGRR), as <see cref="TerminalThemes.Campbell"/> holds them.</summary>
    private static ColorRgb FromColorRef(uint colorRef) =>
        new() { R = (byte)colorRef, G = (byte)(colorRef >> 8), B = (byte)(colorRef >> 16) };

    private static Color ToColor(ColorRgb c) => Color.FromRgb(c.R, c.G, c.B);

    private static uint Pack(ColorRgb c) => (uint)(c.R << 16 | c.G << 8 | c.B);

    private static Color ToColor(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static ScreenRow BuildRow(RenderStateRow row, ColorRgb defaultFg, ColorRgb defaultBg)
    {
        var runs = ImmutableArray.CreateBuilder<ScreenRun>();
        var text = new StringBuilder();
        var column = 0;
        var start = 0;
        var cells = 0;
        var key = default(RunKey);

        foreach (var cell in row.Cells)
        {
            // The right half of a wide character: its left half already counted both cells.
            if (cell.Wide == CellWide.SpacerTail) continue;
            var wide = cell.Wide == CellWide.Wide;
            var style = cell.Style;
            var next = new RunKey(
                Pack(cell.FgColor ?? defaultFg),
                Pack(cell.BgColor ?? defaultBg),
                (style.Bold ? ScreenStyle.Bold : 0)
                | (style.Italic ? ScreenStyle.Italic : 0)
                | (style.Underline != 0 ? ScreenStyle.Underline : 0)
                | (style.Inverse ? ScreenStyle.Inverse : 0)
                | (style.Faint ? ScreenStyle.Faint : 0),
                wide);
            if (cells > 0 && next != key)
            {
                runs.Add(Run(start, cells, text, key));
                text.Clear();
                start = column;
                cells = 0;
            }
            key = next;
            text.Append(cell.HasText && !string.IsNullOrEmpty(cell.Grapheme) ? cell.Grapheme : " ");
            var width = wide ? 2 : 1;
            cells += width;
            column += width;
        }
        if (cells > 0) runs.Add(Run(start, cells, text, key));
        return new ScreenRow(runs.ToImmutable(), row.Wrap);
    }

    private static ScreenRow BlankRow(int cols, ColorRgb fg, ColorRgb bg) =>
        new([new ScreenRun(0, cols, new string(' ', cols), ToColor(fg), ToColor(bg), ScreenStyle.None, false)], false);

    private static ScreenRun Run(int start, int cells, StringBuilder text, RunKey key) =>
        new(start, cells, text.ToString(), ToColor(key.Fg), ToColor(key.Bg), key.Style, key.Wide);

    /// <summary>Marks the render state clean, globally and per row, so the next <see cref="RenderState.Update"/> flags
    /// only what changed after this snapshot. The bindings don't wrap these setters, so the raw ABI does it.</summary>
    private unsafe void ClearDirty()
    {
        if (renderHandle == IntPtr.Zero) return;
        var clean = (int)RenderStateDirty.False;
        GhosttyVtNative.ghostty_render_state_set(renderHandle, GhosttyRenderStateOption.GHOSTTY_RENDER_STATE_OPTION_DIRTY, &clean);

        IntPtr iterator = IntPtr.Zero;
        if (GhosttyVtNative.ghostty_render_state_row_iterator_new(null, &iterator) != GhosttyResult.GHOSTTY_SUCCESS) return;
        try
        {
            if (GhosttyVtNative.ghostty_render_state_get(renderHandle, GhosttyRenderStateData.GHOSTTY_RENDER_STATE_DATA_ROW_ITERATOR, &iterator)
                != GhosttyResult.GHOSTTY_SUCCESS) return;
            byte notDirty = 0;
            while (GhosttyVtNative.ghostty_render_state_row_iterator_next(iterator) != 0)
                GhosttyVtNative.ghostty_render_state_row_set(iterator, GhosttyRenderStateRowOption.GHOSTTY_RENDER_STATE_ROW_OPTION_DIRTY, &notDirty);
        }
        finally { GhosttyVtNative.ghostty_render_state_row_iterator_free(iterator); }
    }

    /// <summary>What Windows Terminal answers to DA1 and DA2 (<c>ESC[?61;6;7;14;21;22;23;24;28;32;42c</c>,
    /// <c>ESC[&gt;0;10;1c</c>), so a CLI that probes the terminal sees the one it ran under before.</summary>
    private static readonly DeviceAttributes WindowsTerminalAttributes = new()
    {
        ConformanceLevel = 61,
        Features = [6, 7, 14, 21, 22, 23, 24, 28, 32, 42],
        DeviceType = 0,
        FirmwareVersion = 10,
        RomCartridge = 1,
    };

    private readonly record struct RunKey(uint Fg, uint Bg, ScreenStyle Style, bool Wide);
}
