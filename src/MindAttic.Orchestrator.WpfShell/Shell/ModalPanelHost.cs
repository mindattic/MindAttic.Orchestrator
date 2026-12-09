using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// The modal panels (M.ORCH-T4461): while the <see cref="Navigator"/> is on a panel that <see cref="OrchestratorPanels.IsModal"/>
/// names, its <see cref="PanelPage"/> shows in the kit's MaModal over the page that was shown, titled from the panel table.
/// Esc, the close button and the backdrop close it through <see cref="Navigator.ClosePanel"/>, back to that page. It lies
/// over the whole window, last in its root grid.
/// </summary>
public sealed class ModalPanelHost : Grid
{
    private readonly Navigator _navigator = ((App)Application.Current).Navigator;
    private readonly MaModal _modal = new();
    private string? _name;

    public ModalPanelHost()
    {
        AutomationProperties.SetAutomationId(_modal, "ModalPanel");
        _modal.Closed += (_, _) => _navigator.ClosePanel();
        Children.Add(_modal);
        Loaded += (_, _) =>
        {
            _navigator.Changed -= Show;
            _navigator.Changed += Show;
            Show();
        };
        Unloaded += (_, _) => _navigator.Changed -= Show;
    }

    private void Show()
    {
        var name = Navigator.IsModal(_navigator.Current) ? ((OrchestratorRoute.Panel)_navigator.Current!).Name : null;
        if (name == _name) return;
        _name = name;
        var old = _modal.Content;
        _modal.Content = name is null ? null : new PanelPage(name);
        (old as IDisposable)?.Dispose();
        _modal.Title = OrchestratorPanels.Title(name) ?? "";
        _modal.IsOpen = name is not null;
    }
}
