using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MindAttic.Orchestrator.WpfShell.KitGaps;

/// <summary>
/// A title over a muted description in the middle of its space, as the Electron kit's EmptyState (M.ORCH-T4372). The WPF
/// kit has none, so this is stock TextBlocks in the kit's MaHeading and MaMutedText styles (docs\electron\wpf-shell.md).
/// </summary>
public sealed class EmptyState : StackPanel
{
    private readonly TextBlock _title = new() { HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _description = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };

    public EmptyState()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(24);
        _title.SetResourceReference(StyleProperty, "MaHeading");
        _description.SetResourceReference(StyleProperty, "MaMutedText");
        AutomationProperties.SetAutomationId(_title, "EmptyStateTitle");
        AutomationProperties.SetAutomationId(_description, "EmptyStateDescription");
        Children.Add(_title);
        Children.Add(_description);
        Description = null;
    }

    public string? Title
    {
        get => _title.Text;
        set => _title.Text = value ?? "";
    }

    /// <summary>The muted line under the title; it takes no room when empty.</summary>
    public string? Description
    {
        get => _description.Text;
        set
        {
            _description.Text = value ?? "";
            _description.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
