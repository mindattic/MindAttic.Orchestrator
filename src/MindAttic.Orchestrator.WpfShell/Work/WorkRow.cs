using System.Windows;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;

namespace MindAttic.Orchestrator.WpfShell.Work;

/// <summary>
/// The pieces of Electron's work.css rows (M.ORCH-T4496): a row of cells where the line takes what is left and is cut with an
/// ellipsis, the repo in semibold, the note and the empty line muted and small, a section heading and a badge by its kind.
/// </summary>
internal static class WorkRow
{
    /// <summary>A row of <paramref name="cells"/> 8 apart; the one that is a <see cref="Line"/> fills the width.</summary>
    public static Grid Create(params UIElement?[] cells)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        var column = 0;
        foreach (var cell in cells)
        {
            if (cell is null) continue;
            var fill = cell is TextBlock { Tag: LineTag };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = fill ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            if (cell is FrameworkElement element && column > 0) element.Margin = new Thickness(8, element.Margin.Top, element.Margin.Right, element.Margin.Bottom);
            Grid.SetColumn(cell, column++);
            row.Children.Add(cell);
        }
        return row;
    }

    private const string LineTag = "line";

    /// <summary>orch-work__repo: the repo, semibold.</summary>
    public static TextBlock Repo(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>orch-work__line: the row's one line, cut with an ellipsis.</summary>
    public static TextBlock Line(string? text) => new()
    {
        Text = text ?? "",
        Tag = LineTag,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>orch-work__note: muted, small.</summary>
    public static TextBlock Note(string? text)
    {
        var note = new TextBlock { Text = text ?? "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        note.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
        return note;
    }

    /// <summary>orch-work__empty: a muted line where a list has nothing.</summary>
    public static TextBlock Empty(string text)
    {
        var empty = Note(text);
        empty.Margin = new Thickness(0, 0, 0, 4);
        return empty;
    }

    /// <summary>orch-work__heading: a section's small semibold heading.</summary>
    public static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 8, 0, 4),
    };

    /// <summary>The Electron kit's Badge by kind (good, warn, bad, info, neutral) as an MaBadge in the matching brush.</summary>
    public static MaBadge Badge(string text, string kind)
    {
        var badge = new MaBadge { Content = text, VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(Control.ForegroundProperty, kind switch
        {
            "good" => "MaGood",
            "warn" => "MaWarn",
            "bad" => "MaBad",
            "info" => "MaAccent",
            _ => "MaMuted",
        });
        return badge;
    }

    /// <summary>"Assigned (3)": a list's label with its count, as work.ts's listLabel.</summary>
    public static string Label(string label, int count) => $"{label} ({count:N0})";
}
