using System.Windows;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Mvvm;

namespace MindAttic.Orchestrator.WpfShell.Notices;

/// <summary>
/// The window's toasts (M.ORCH-T4490): the kit's MaToastHost over the page, filled by a <see cref="ToastBridge"/> made when
/// the layer first loads in a window and disposed when that window closes. A click on a toast opens what it names; its
/// dismiss button takes it away.
/// </summary>
public partial class ToastLayer : UserControl
{
    private ToastBridge? _bridge;

    public ToastLayer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_bridge is not null || Window.GetWindow(this) is not { } window) return;
        var bridge = _bridge = new ToastBridge(((App)Application.Current).Host.Client, window);
        Toasts.ItemsSource = bridge.Toasts;
        Toasts.OpenCommand = new RelayCommand(item => { if (item is ToastItem toast) bridge.Open(toast); });
        Toasts.DismissCommand = new RelayCommand(item => { if (item is ToastItem toast) bridge.Dismiss(toast); });
        window.Closed += (_, _) => bridge.Dispose();
    }
}
