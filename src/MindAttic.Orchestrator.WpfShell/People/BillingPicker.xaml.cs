using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.People;

/// <summary>
/// The billing destination picker (M.ORCH-T4517), as Electron's people\BillingPicker.tsx and orgsBilling.ts: who every CLI bills
/// now (the billing slice's headline, detail and each CLI's own line) and the two destinations, Claude Team and the Vault's API
/// key. Picking one changes nothing; only Apply runs cmd.billing.set, and for the API key only after a confirm, so the API key
/// is never chosen on its own. Before the daemon publishes, neither is shown chosen.
/// </summary>
public partial class BillingPicker : UserControl, IDisposable
{
    /// <summary>The two destinations as the picker names them (Core's BillingModes.Name), as orgsBilling.ts's billingModes.</summary>
    public static readonly IReadOnlyList<(BillingMode Mode, string Label, string Note)> BillingModes =
    [
        (BillingMode.Team, "Claude Team", "Every CLI bills its own login's seat."),
        (BillingMode.Api, "API key", "Every CLI bills the Vault's API key. For emergencies only."),
    ];

    private readonly SliceViewModel<BillingSlice> _billing;
    private readonly Dictionary<BillingMode, MaButton> _modes = [];
    private BillingMode? _picked;
    private bool _applying;

    public BillingPicker()
    {
        InitializeComponent();
        foreach (var (mode, label, note) in BillingModes)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            text.Inlines.Add($"{label}: ");
            var muted = new Run(note);
            muted.SetResourceReference(TextElement.ForegroundProperty, "MaMuted");
            text.Inlines.Add(muted);
            var button = new MaButton
            {
                GroupName = "BillingMode",
                Content = text,
                HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 4),
            };
            button.SetResourceReference(MaButton.CheckedBorderBrushProperty, "MaAccent");
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) =>
            {
                _picked = mode;
                Show();
            };
            _modes[mode] = button;
            Modes.Children.Add(button);
        }
        _billing = new SliceViewModel<BillingSlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.Billing, Dispatcher);
        _billing.PropertyChanged += (_, _) => Show();
        Show();
    }

    /// <summary>What the daemon published as a destination; null before it publishes or for anything that isn't one.</summary>
    public static BillingMode? CurrentMode(BillingSlice? billing) => billing?.Mode switch
    {
        "team" => BillingMode.Team,
        "api" => BillingMode.Api,
        _ => null,
    };

    /// <summary>Apply's mode: only a destination the person picked that isn't the one billing now.</summary>
    public static BillingMode? ApplyMode(BillingSlice? billing, BillingMode? picked) => picked == CurrentMode(billing) ? null : picked;

    public void Dispose() => _billing.Dispose();

    private void Show()
    {
        var billing = _billing.Value;
        Headline.Text = billing?.Headline ?? "";
        Headline.Visibility = Headline.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Detail.Text = billing?.Detail ?? "";
        Detail.Visibility = Detail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var shown = _picked ?? CurrentMode(billing);
        foreach (var (mode, button) in _modes) button.IsChecked = mode == shown;
        Apply.IsEnabled = !_applying && ApplyMode(billing, _picked) is not null;
        Clis.Children.Clear();
        foreach (var line in billing?.Clis ?? [])
        {
            var block = new TextBlock { Text = line.Trim(), TextTrimming = TextTrimming.CharacterEllipsis };
            block.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
            Clis.Children.Add(block);
        }
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (ApplyMode(_billing.Value, _picked) is not { } mode) return;
        // Switching to the API key spends API credits, so it takes a second, explicit yes (orgsBilling.ts's needsConfirm).
        if (mode == BillingMode.Api && MaMessageBox.Show(Application.Current.MainWindow,
                "Every CLI will bill the Vault's API key in API credits until you switch back to Claude Team. Use it for emergencies only.",
                "Bill the API key?", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;
        _applying = true;
        Show();
        try
        {
            if (await PeopleView.CallAsync<bool>(OrchestratorMethodNames.CmdBillingSet, new CmdBillingSetParams(mode), "Couldn't switch billing"))
                _picked = null;
        }
        finally
        {
            _applying = false;
            Show();
        }
    }
}
