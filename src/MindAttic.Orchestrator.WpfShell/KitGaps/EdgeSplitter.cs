using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MindAttic.Orchestrator.WpfShell.KitGaps;

/// <summary>
/// A vertical edge dragged sideways, as the Electron kit's Splitter (M.ORCH-T4466). The WPF kit has none, so this is a stock
/// <see cref="Thumb"/> drawn as a 1px rule in the kit's MaChromeBorder brush on a wider grip (docs\electron\wpf-shell.md).
/// </summary>
public sealed class EdgeSplitter : Thumb
{
    public EdgeSplitter()
    {
        Width = 5;
        Cursor = Cursors.SizeWE;
        Focusable = false;
        AutomationProperties.SetName(this, "Resize the sidebar");
        var edge = new FrameworkElementFactory(typeof(Border));
        edge.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        edge.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0));
        edge.SetResourceReference(Border.BorderBrushProperty, "MaChromeBorder");
        Template = new ControlTemplate(typeof(EdgeSplitter)) { VisualTree = edge };
    }
}
