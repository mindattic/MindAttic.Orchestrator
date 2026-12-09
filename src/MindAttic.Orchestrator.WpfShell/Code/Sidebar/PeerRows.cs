using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>
/// Another machine's CLI Stop (M.ORCH-T4469), as Electron's LeafRow PeerStop: on a CLI row of another mesh machine only, it
/// asks, then ends the CLI there through its gateway (cmd.mesh.stopOnPeer). The answer is the login's "said" line, which its
/// row shows. Its DataContext is the tree node.
/// </summary>
public sealed class PeerStop : Button
{
    private readonly App _app = (App)Application.Current;
    private bool _sending;

    public PeerStop()
    {
        Content = "✕";
        FontSize = 10;
        Padding = new Thickness(4, 0, 4, 0);
        MinWidth = 0;
        MinHeight = 0;
        Height = 18;
        Margin = new Thickness(4, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(StyleProperty, "MaToolButton");
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MaTreeNode { Tag: SidebarRow old }) old.PropertyChanged -= OnRowChanged;
            if (e.NewValue is MaTreeNode { Tag: SidebarRow row }) row.PropertyChanged += OnRowChanged;
            Show();
        };
        Click += OnClick;
    }

    private SidebarItem? Item => (DataContext as MaTreeNode)?.Tag is SidebarRow row ? row.Item : null;

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Show();

    private void Show()
    {
        if (Item is { Kind: SidebarRowKind.Cli, Cli: { } cli, Machine: { IsThis: false } machine })
        {
            var tip = $"Stop {cli.Title} on {machine.Name}";
            ToolTip = tip;
            AutomationProperties.SetName(this, tip);
            Visibility = Visibility.Visible;
        }
        else Visibility = Visibility.Collapsed;
        IsEnabled = !_sending;
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Item is not { Kind: SidebarRowKind.Cli, Cli: { } cli, Machine: { IsThis: false } machine }) return;
        var owner = Window.GetWindow(this) ?? Application.Current.MainWindow;
        var ok = MaMessageBox.Show(owner, $"Stop {cli.Title} on {machine.Name}?", "Stop CLI", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        var peer = SidebarNodes.PeerCliParams(machine, cli);
        var stop = new CmdMeshStopOnPeerParams(peer.Gateway, peer.SessionId);
        _sending = true;
        Show();
        Task.Run(async () =>
        {
            string? problem = null;
            try
            {
                await _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdMeshStopOnPeer, stop).ConfigureAwait(false);
            }
            catch (HostCallException failed)
            {
                problem = $"{cli.Title}: {failed.Message}";
            }
            _ = Dispatcher.BeginInvoke(() =>
            {
                _sending = false;
                Show();
                if (problem is not null)
                    MaMessageBox.Show(Window.GetWindow(this) ?? Application.Current.MainWindow, problem, "Stop CLI", MessageBoxButton.OK, MessageBoxImage.Warning);
            });
        });
    }
}
