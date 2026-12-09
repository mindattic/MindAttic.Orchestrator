using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.WpfShell.KitGaps;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// code/panel/{name} (M.ORCH-T4461), as Electron's PanelPage.tsx: the panel a module registered under that name
/// (<see cref="ShellRegistry.Panel"/>), the panel's title from <see cref="OrchestratorPanels"/> until a module has it, and
/// "No such panel" for a name no panel has. A panel that is <see cref="IDisposable"/> is disposed with the page.
/// </summary>
public partial class PanelPage : UserControl, IDisposable
{
    public PanelPage(string name)
    {
        InitializeComponent();
        var title = OrchestratorPanels.Title(name);
        var panel = title is null ? null : ((App)Application.Current).Modules.CreatePanel(name);
        Content = panel
            ?? (title is null
                ? new EmptyState { Title = "No such panel", Description = $"No panel is named {name}." }
                : new EmptyState { Title = title });
    }

    public void Dispose() => (Content as IDisposable)?.Dispose();
}

/// <summary>The page of every panel route; a modal panel's route shows the page behind it, so it reaches <see cref="ModalPanelHost"/> instead.</summary>
public sealed class PanelPageModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Page<OrchestratorRoute.Panel>(route => new PanelPage(route.Name));
}
