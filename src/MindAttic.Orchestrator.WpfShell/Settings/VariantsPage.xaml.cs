using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MindAttic.Components.Wpf.Controls;

namespace MindAttic.Orchestrator.WpfShell.Settings;

/// <summary>The Variants page (M.ORCH-T4518): each of <see cref="Variants"/>' badges and colours beside its name.</summary>
public partial class VariantsPage : UserControl
{
    public VariantsPage()
    {
        InitializeComponent();
        foreach (var status in Variants.TabStatuses) TabStatusRow.Children.Add(Item(Badge(status), status.Name));
        foreach (var state in Variants.TaskStates) TaskStateRow.Children.Add(Item(Swatch(brushKey: state.BrushKey), state.Label));
        foreach (var hex in Variants.NodeColours)
            NodeColourRow.Children.Add(Item(Swatch(brush: (Brush)new BrushConverter().ConvertFromInvariantString(hex)!), hex));
    }

    /// <summary>A tab status's badge in its brush, its mark a spinner, a glyph or text, named for its label.</summary>
    public static MaBadge Badge(TabStatusSpec status)
    {
        var badge = new MaBadge { ToolTip = status.Label, Glyph = status.Glyph ?? "" };
        badge.SetResourceReference(Control.ForegroundProperty, status.BrushKey);
        AutomationProperties.SetName(badge, status.Label);
        if (status.Spinner is { } kind)
        {
            var spinner = new MaSpinner { Kind = kind, Width = 12, Height = 12 };
            spinner.SetResourceReference(MaSpinner.StrokeProperty, status.BrushKey);
            badge.Content = spinner;
        }
        else if (status.Text is { } text)
        {
            badge.Content = text;
        }
        return badge;
    }

    /// <summary>A small square of colour: a kit brush by key, or a brush of its own.</summary>
    private static Border Swatch(string? brushKey = null, Brush? brush = null)
    {
        var swatch = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), Background = brush };
        if (brushKey is not null) swatch.SetResourceReference(Border.BackgroundProperty, brushKey);
        return swatch;
    }

    private static StackPanel Item(FrameworkElement mark, string name)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 8) };
        mark.VerticalAlignment = VerticalAlignment.Center;
        mark.Margin = new Thickness(0, 0, 6, 0);
        item.Children.Add(mark);
        var text = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
        item.Children.Add(text);
        return item;
    }
}
