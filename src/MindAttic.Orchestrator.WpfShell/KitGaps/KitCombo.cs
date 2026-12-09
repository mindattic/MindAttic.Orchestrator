using System.Windows;
using System.Windows.Controls;

namespace MindAttic.Orchestrator.WpfShell.KitGaps;

/// <summary>
/// A drop-down pick, as the Electron kit's Select and Combo (M.ORCH-T4505). The WPF kit has none (MaPicker is the person
/// picker), so this is a stock ComboBox in the kit's MaText, MaSurface and MaFieldBorder brushes (docs\electron\wpf-shell.md).
/// Its items are <see cref="ComboBoxItem"/>s whose Tag is the value; <see cref="SetOptions"/> refills them only when they change,
/// so a slice that updates while the list is open doesn't close it.
/// </summary>
public sealed class KitCombo : ComboBox
{
    private string? _shown;

    public KitCombo()
    {
        SetResourceReference(ForegroundProperty, "MaText");
        SetResourceReference(BackgroundProperty, "MaSurface");
        SetResourceReference(BorderBrushProperty, "MaFieldBorder");
        Padding = new Thickness(6, 4, 6, 4);
        MinHeight = 28;
    }

    /// <summary>The picked item's value, or null when none is picked.</summary>
    public string? Value => (SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>Shows <paramref name="options"/> (value, label, why it can't be picked) with <paramref name="value"/> picked.</summary>
    public void SetOptions(IEnumerable<(string Value, string Label, string? Disabled)> options, string? value)
    {
        var list = options.ToList();
        var shown = string.Join("\n", list.Select(o => $"{o.Value}\t{o.Label}\t{o.Disabled}"));
        if (shown != _shown)
        {
            _shown = shown;
            Items.Clear();
            foreach (var (optionValue, label, disabled) in list)
                Items.Add(new ComboBoxItem { Content = label, Tag = optionValue, IsEnabled = disabled is null, ToolTip = disabled });
        }
        var picked = Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals((string)item.Tag, value, StringComparison.Ordinal));
        if (!ReferenceEquals(SelectedItem, picked)) SelectedItem = picked;
    }
}
