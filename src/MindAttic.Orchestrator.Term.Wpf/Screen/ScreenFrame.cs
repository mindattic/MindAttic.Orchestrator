using System.Collections.Immutable;
using System.Windows.Media;
using Ghostty.Vt.Enums;

namespace MindAttic.Orchestrator.Term.Wpf.Screen;

/// <summary>
/// One immutable picture of a <see cref="TermScreen"/>'s viewport (M.ORCH-T3456), safe to hand from the thread that built
/// it to the UI thread. A row that did not change since the previous frame is the same <see cref="ScreenRow"/> object, so
/// a view redraws only the rows whose reference changed.
/// </summary>
/// <param name="Version">The screen's <see cref="TermScreen.Version"/> this frame shows.</param>
/// <param name="Cols">The viewport's width in cells.</param>
/// <param name="Rows">The viewport's rows, top to bottom.</param>
/// <param name="Cursor">Where the cursor is and how it looks.</param>
/// <param name="Scroll">The scrollbar: the whole buffer, the viewport's place in it and its length, in rows.</param>
/// <param name="Foreground">The default foreground (Campbell's unless the CLI changed it).</param>
/// <param name="Background">The default background, which the view paints behind every row.</param>
public sealed record ScreenFrame(
    long Version,
    int Cols,
    ImmutableArray<ScreenRow> Rows,
    ScreenCursor Cursor,
    ScreenScroll Scroll,
    Color Foreground,
    Color Background);

/// <summary>A viewport row as styled runs that together cover its cells left to right.</summary>
/// <param name="Runs">The runs; a run never mixes narrow and wide cells.</param>
/// <param name="Wrapped">Whether the row soft-wraps into the next one (a long line, not a line break).</param>
public sealed record ScreenRow(ImmutableArray<ScreenRun> Runs, bool Wrapped);

/// <summary>Cells sharing one look. Colours are resolved (palette indexes through Campbell, defaults filled in); an
/// <see cref="ScreenStyle.Inverse"/> run is left for the view to swap.</summary>
/// <param name="Column">The first cell.</param>
/// <param name="Cells">How many cells it covers: one per character, two per wide (CJK, emoji) one.</param>
/// <param name="Text">The characters, a blank as a space; a wide character's spacer cell adds nothing.</param>
/// <param name="Wide">Whether every character in it is two cells wide.</param>
public readonly record struct ScreenRun(int Column, int Cells, string Text, Color Foreground, Color Background, ScreenStyle Style, bool Wide);

/// <summary>The attributes a run is drawn with.</summary>
[Flags]
public enum ScreenStyle : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Inverse = 8,
    Faint = 16,
}

/// <summary>The cursor in viewport cells; not <paramref name="Visible"/> when the CLI hid it or it is scrolled out of view.</summary>
public sealed record ScreenCursor(int X, int Y, bool Visible, CursorVisualStyle Style, bool Blinking);

/// <summary>The scrollbar in rows: <paramref name="Total"/> is scrollback plus viewport, <paramref name="Offset"/> the
/// viewport's first row in it, <paramref name="Length"/> the viewport's height.</summary>
public readonly record struct ScreenScroll(int Total, int Offset, int Length)
{
    /// <summary>Whether the viewport shows the newest rows.</summary>
    public bool AtBottom => Offset + Length >= Total;
}
