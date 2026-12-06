using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Ghostty.Vt.Enums;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>
/// Draws a <see cref="ScreenFrame"/> the way the native renderer looks (M.ORCH-T3458): pure WPF, one
/// <see cref="DrawingVisual"/> per viewport row holding that row's backgrounds, glyph runs and underlines in a monospace
/// font at <see cref="FontPoints"/>, and one more for the cursor. A row is re-rendered only when the frame hands it a
/// different <see cref="ScreenRow"/> object (or the font changed), and nothing is built while the element is not visible.
/// </summary>
public sealed class TerminalTextView : FrameworkElement
{
    /// <summary>The fonts tried in order: Cascadia Mono, then the Cascadia Code the native renderer uses, then Consolas.</summary>
    public const string FontFamilyNames = "Cascadia Mono, " + RelayTerminal.FontFamilyName + ", Consolas";

    private static readonly TimeSpan BlinkInterval = TimeSpan.FromMilliseconds(530);

    private readonly VisualCollection visuals;
    private readonly List<DrawingVisual> rowVisuals = [];
    private readonly List<ScreenRow?> drawnRows = [];
    private readonly DrawingVisual cursorVisual = new();
    private readonly DispatcherTimer blinkTimer;
    private readonly Dictionary<Color, SolidColorBrush> brushes = [];
    private ScreenFrame? frame;
    private bool framePending;
    private bool cursorShown = true;
    private short fontPoints = RelayTerminal.FontSizePoints;
    private Faces? faces;

    public TerminalTextView()
    {
        visuals = new VisualCollection(this) { cursorVisual };
        blinkTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = BlinkInterval };
        blinkTimer.Tick += (_, _) =>
        {
            cursorShown = !cursorShown;
            cursorVisual.Opacity = cursorShown ? 1 : 0;
        };
        SnapsToDevicePixels = true;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && framePending) Render();
            UpdateBlink();
        };
        Unloaded += (_, _) => blinkTimer.Stop();
    }

    /// <summary>The font size in points; changing it rebuilds every row.</summary>
    public short FontPoints
    {
        get => fontPoints;
        set
        {
            if (value <= 0 || value == fontPoints) return;
            fontPoints = value;
            faces = null;
            InvalidateRows();
            InvalidateMeasure();
            Render();
        }
    }

    /// <summary>One cell's size in device-independent pixels at the current font.</summary>
    public Size CellSize
    {
        get
        {
            var f = Fonts;
            return new Size(f.CellWidth, f.CellHeight);
        }
    }

    /// <summary>The frame last handed in, drawn or waiting for the element to become visible.</summary>
    public ScreenFrame? Frame => frame;

    /// <summary>Shows <paramref name="next"/>: rows whose object differs from the last drawn one are rebuilt, the rest kept.
    /// While the element is hidden the frame is only kept, and drawn once it is shown. UI thread.</summary>
    public void Show(ScreenFrame next)
    {
        ArgumentNullException.ThrowIfNull(next);
        var resized = frame is null || frame.Cols != next.Cols || frame.Rows.Length != next.Rows.Length;
        var recoloured = frame is not null && frame.Background != next.Background;
        frame = next;
        if (recoloured)
        {
            InvalidateRows();
            InvalidateVisual();
        }
        if (resized) InvalidateMeasure();
        framePending = true;
        if (IsVisible) Render();
    }

    /// <summary>Drops every row's drawing, for <see cref="Show"/> or a font change to rebuild.</summary>
    private void InvalidateRows()
    {
        for (var i = 0; i < drawnRows.Count; i++) drawnRows[i] = null;
        framePending = true;
    }

    private void Render()
    {
        var f = frame;
        if (f is null) return;
        framePending = false;
        var fonts = Fonts;
        while (rowVisuals.Count < f.Rows.Length)
        {
            var visual = new DrawingVisual();
            rowVisuals.Add(visual);
            drawnRows.Add(null);
            visuals.Insert(visuals.Count - 1, visual);
        }
        while (rowVisuals.Count > f.Rows.Length)
        {
            var last = rowVisuals.Count - 1;
            visuals.Remove(rowVisuals[last]);
            rowVisuals.RemoveAt(last);
            drawnRows.RemoveAt(last);
        }
        for (var y = 0; y < f.Rows.Length; y++)
        {
            var row = f.Rows[y];
            if (ReferenceEquals(row, drawnRows[y])) continue;
            drawnRows[y] = row;
            var visual = rowVisuals[y];
            visual.Offset = new Vector(0, y * fonts.CellHeight);
            using var dc = visual.RenderOpen();
            DrawRow(dc, row, f, fonts);
        }
        DrawCursor(f, fonts);
        UpdateBlink();
    }

    private void DrawRow(DrawingContext dc, ScreenRow row, ScreenFrame f, Faces fonts)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var run in row.Runs)
        {
            var (fg, bg) = (run.Style & ScreenStyle.Inverse) != 0 ? (run.Background, run.Foreground) : (run.Foreground, run.Background);
            var x = run.Column * fonts.CellWidth;
            var width = run.Cells * fonts.CellWidth;
            if (bg != f.Background) dc.DrawRectangle(Brush(bg), null, new Rect(x, 0, width, fonts.CellHeight));
            if ((run.Style & ScreenStyle.Faint) != 0) fg = Color.FromArgb(0xFF, (byte)((fg.R + bg.R) / 2), (byte)((fg.G + bg.G) / 2), (byte)((fg.B + bg.B) / 2));
            var brush = Brush(fg);
            if (!string.IsNullOrWhiteSpace(run.Text))
            {
                var glyphs = fonts.For(run.Style);
                var advance = run.Wide ? fonts.CellWidth * 2 : fonts.CellWidth;
                // A combining mark or a cluster makes the text longer than its cells: only font fallback lays that out.
                var glyphRun = run.Text.Length * (run.Wide ? 2 : 1) == run.Cells ? glyphs.Build(run.Text, new Point(x, fonts.Baseline), advance, (float)dpi) : null;
                if (glyphRun is not null) dc.DrawGlyphRun(brush, glyphRun);
                else DrawFallbackText(dc, run.Text, x, advance, brush, glyphs, fonts, dpi);
            }
            if ((run.Style & ScreenStyle.Underline) != 0)
            {
                var thickness = Math.Max(1, fonts.UnderlineThickness);
                dc.DrawRectangle(brush, null, new Rect(x, fonts.UnderlineY, width, thickness));
            }
        }
    }

    // Characters the primary font lacks (emoji, most CJK): FormattedText falls back through the system's font links, one
    // character per cell slot so the grid stays aligned.
    private static void DrawFallbackText(DrawingContext dc, string text, double x, double advance, Brush brush, GlyphFace face, Faces fonts, double dpi)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        var slot = 0;
        while (e.MoveNext())
        {
            var element = (string)e.Current;
            var formatted = new FormattedText(element, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                face.Typeface, fonts.EmSize, brush, dpi) { MaxLineCount = 1 };
            var top = fonts.Baseline - formatted.Baseline;
            dc.DrawText(formatted, new Point(x + slot * advance, top));
            slot++;
        }
    }

    private void DrawCursor(ScreenFrame f, Faces fonts)
    {
        using var dc = cursorVisual.RenderOpen();
        var c = f.Cursor;
        if (!c.Visible || c.X < 0 || c.Y < 0 || c.X >= f.Cols || c.Y >= f.Rows.Length) return;
        var x = c.X * fonts.CellWidth;
        var y = c.Y * fonts.CellHeight;
        var wide = false;
        foreach (var run in f.Rows[c.Y].Runs)
            if (c.X >= run.Column && c.X < run.Column + run.Cells) { wide = run.Wide; break; }
        var width = wide ? fonts.CellWidth * 2 : fonts.CellWidth;
        var brush = Brush(f.Foreground);
        var thin = Math.Max(1, Math.Round(fonts.CellHeight / 12));
        switch (c.Style)
        {
            case CursorVisualStyle.Block:
                dc.PushOpacity(0.6);
                dc.DrawRectangle(brush, null, new Rect(x, y, width, fonts.CellHeight));
                dc.Pop();
                break;
            case CursorVisualStyle.BlockHollow:
                dc.DrawRectangle(null, new Pen(brush, 1), new Rect(x + 0.5, y + 0.5, width - 1, fonts.CellHeight - 1));
                break;
            case CursorVisualStyle.Underline:
                dc.DrawRectangle(brush, null, new Rect(x, y + fonts.CellHeight - thin, width, thin));
                break;
            default:
                dc.DrawRectangle(brush, null, new Rect(x, y, thin, fonts.CellHeight));
                break;
        }
    }

    private void UpdateBlink()
    {
        var blink = IsVisible && frame is { Cursor: { Visible: true, Blinking: true } };
        if (blink == blinkTimer.IsEnabled) return;
        cursorShown = true;
        cursorVisual.Opacity = 1;
        if (blink) blinkTimer.Start(); else blinkTimer.Stop();
    }

    private SolidColorBrush Brush(Color color)
    {
        if (brushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        brush.Freeze();
        // Truecolor output could name thousands of colours over a long session; start over rather than grow without bound.
        if (brushes.Count >= 4096) brushes.Clear();
        brushes[color] = brush;
        return brush;
    }

    private Faces Fonts => faces ??= new Faces(fontPoints);

    protected override int VisualChildrenCount => visuals.Count;

    protected override Visual GetVisualChild(int index) => visuals[index];

    protected override Size MeasureOverride(Size availableSize)
    {
        var f = frame;
        if (f is null) return default;
        var fonts = Fonts;
        return new Size(f.Cols * fonts.CellWidth, f.Rows.Length * fonts.CellHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        // The default background behind every row, so only cells with their own background need a rectangle.
        if (frame is { } f) dc.DrawRectangle(Brush(f.Background), null, new Rect(RenderSize));
    }

    /// <summary>The four faces (regular, bold, italic, bold italic) at one size, and the cell metrics they share.</summary>
    private sealed class Faces
    {
        private readonly GlyphFace regular, bold, italic, boldItalic;

        public Faces(short points)
        {
            EmSize = points * 96.0 / 72.0;
            var family = new FontFamily(FontFamilyNames);
            regular = new GlyphFace(new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), EmSize);
            bold = new GlyphFace(new Typeface(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), EmSize);
            italic = new GlyphFace(new Typeface(family, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal), EmSize);
            boldItalic = new GlyphFace(new Typeface(family, FontStyles.Italic, FontWeights.Bold, FontStretches.Normal), EmSize);
            var g = regular.Glyphs;
            CellWidth = g is not null && g.CharacterToGlyphMap.TryGetValue('M', out var m) ? g.AdvanceWidths[m] * EmSize : EmSize * 0.6;
            CellWidth = Math.Round(CellWidth, 2);
            var height = g?.Height ?? 1.2;
            var baseline = g?.Baseline ?? 0.95;
            CellHeight = Math.Ceiling(height * EmSize);
            Baseline = Math.Round(baseline * EmSize);
            UnderlineY = Baseline + Math.Round(-(g?.UnderlinePosition ?? -0.1) * EmSize);
            UnderlineThickness = Math.Round((g?.UnderlineThickness ?? 0.05) * EmSize);
        }

        public double EmSize { get; }
        public double CellWidth { get; }
        public double CellHeight { get; }
        public double Baseline { get; }
        public double UnderlineY { get; }
        public double UnderlineThickness { get; }

        public GlyphFace For(ScreenStyle style) => (style & (ScreenStyle.Bold | ScreenStyle.Italic)) switch
        {
            ScreenStyle.Bold => bold,
            ScreenStyle.Italic => italic,
            ScreenStyle.Bold | ScreenStyle.Italic => boldItalic,
            _ => regular,
        };
    }

    /// <summary>One typeface's glyphs, building a fixed-advance <see cref="GlyphRun"/> per run of text.</summary>
    private sealed class GlyphFace
    {
        public GlyphFace(Typeface typeface, double emSize)
        {
            Typeface = typeface;
            EmSize = emSize;
            Glyphs = typeface.TryGetGlyphTypeface(out var glyphs) ? glyphs : null;
        }

        public Typeface Typeface { get; }
        public double EmSize { get; }
        public GlyphTypeface? Glyphs { get; }

        /// <summary>A glyph run with every character <paramref name="advance"/> wide, or null when this face lacks a
        /// character (or a character is outside the BMP), for the caller to draw through font fallback instead.</summary>
        public GlyphRun? Build(string text, Point origin, double advance, float pixelsPerDip)
        {
            if (Glyphs is null) return null;
            var map = Glyphs.CharacterToGlyphMap;
            var indices = new ushort[text.Length];
            var advances = new double[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsSurrogate(text[i]) || !map.TryGetValue(text[i], out var glyph)) return null;
                indices[i] = glyph;
                advances[i] = advance;
            }
            return new GlyphRun(Glyphs, 0, false, EmSize, pixelsPerDip, indices, origin, advances,
                null, null, null, null, null, null);
        }
    }
}
