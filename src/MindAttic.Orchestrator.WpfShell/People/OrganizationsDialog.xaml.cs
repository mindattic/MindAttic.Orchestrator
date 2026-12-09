using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.People;

/// <summary>
/// panel/orgs (M.ORCH-T4517), as Electron's people\OrganizationsDialog.tsx: every org from the orgs slice, the default first,
/// with who's in it and how many of its repos need you; Show switches the dashboard to it (cmd.orgs.switch, as the sidebar's
/// org pills), the one shown says Shown. Under them, the <see cref="BillingPicker"/>.
/// </summary>
public partial class OrganizationsDialog : UserControl, IDisposable
{
    private readonly SliceViewModel<OrgsSlice> _orgs;
    private bool _switching;

    public OrganizationsDialog()
    {
        InitializeComponent();
        _orgs = new SliceViewModel<OrgsSlice>(((App)Application.Current).Host.Client, OrchestratorStatePaths.Orgs, Dispatcher);
        _orgs.PropertyChanged += (_, _) => Show();
    }

    /// <summary>An org row's line under its name: who's in it and how many of its repos need you, as orgsBilling.ts's orgFacts.</summary>
    public static string OrgFacts(OrgRow org) => string.Join(" · ",
        new[] { org.Summary, org.Waiting > 0 ? $"{org.Waiting} need{(org.Waiting == 1 ? "s" : "")} you" : "" }.Where(part => part.Length > 0));

    /// <summary>Show's org id, or null for the org already shown or one that isn't in the slice, as switchParams.</summary>
    public static string? SwitchTo(OrgsSlice? orgs, string orgId) =>
        orgs is null || orgId == orgs.SelectedId || orgs.Orgs.All(org => org.Id != orgId) ? null : orgId;

    public void Dispose()
    {
        _orgs.Dispose();
        Billing.Dispose();
    }

    private void Show()
    {
        Orgs.Children.Clear();
        foreach (var org in _orgs.Value?.Orgs ?? []) Orgs.Children.Add(Row(org));
    }

    private FrameworkElement Row(OrgRow org)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        if (org.Tip.Length > 0) row.ToolTip = org.Tip;
        FrameworkElement action;
        if (SwitchTo(_orgs.Value, org.Id) is { } orgId)
        {
            var show = new Button { Content = "Show", IsEnabled = !_switching, VerticalAlignment = VerticalAlignment.Center };
            show.SetResourceReference(StyleProperty, "MaButton");
            AutomationProperties.SetName(show, $"Show {org.Name}");
            show.Click += async (_, _) => await Switch(orgId);
            action = show;
        }
        else action = new MaBadge { Content = "Shown", VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(action, Dock.Right);
        row.Children.Add(action);

        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(new TextBlock { Text = org.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var facts = new TextBlock { Text = OrgFacts(org), TextTrimming = TextTrimming.CharacterEllipsis };
        facts.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
        who.Children.Add(facts);
        row.Children.Add(who);
        AutomationProperties.SetName(row, $"{org.Name}: {OrgFacts(org)}");
        return row;
    }

    private async Task Switch(string orgId)
    {
        _switching = true;
        Show();
        try
        {
            await PeopleView.CallAsync<bool>(OrchestratorMethodNames.CmdOrgsSwitch, new CmdOrgsSwitchParams(orgId), "Couldn't show that organization");
        }
        finally
        {
            _switching = false;
            Show();
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => ((App)Application.Current).Navigator.ClosePanel();
}

/// <summary>Registers Organizations and billing under its panel name in <see cref="Client.Routing.OrchestratorPanels"/>.</summary>
public sealed class OrganizationsModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Panel("orgs", () => new OrganizationsDialog());
}
