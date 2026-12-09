using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client.Hosting;
using MindAttic.Orchestrator.WpfShell.Hosting;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// The strip over the page while the connection is Reconnecting or Down (M.ORCH-T4460), as the Electron shell's
/// ConnectionBanner; it clears when the connection returns. Down's tooltip is the last error. The connection gives no
/// attempt count, retry time or retry, so the line has no countdown and the strip no Retry button.
/// </summary>
public partial class ConnectionBanner : UserControl
{
    private readonly ShellHost _host = ((App)Application.Current).Host;
    private Window? _window;

    public ConnectionBanner()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>The banner's line for a lost connection; empty for any other state.</summary>
    public static string Describe(HostState state) => state switch
    {
        HostState.Restarting => "Reconnecting…",
        HostState.Down => "The backend is down.",
        _ => "",
    };

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null || Window.GetWindow(this) is not { } window) return;
        _window = window;
        _host.Changed += OnHostChanged;
        window.Closed += (_, _) => _host.Changed -= OnHostChanged;
        Show();
    }

    private void OnHostChanged() => Dispatcher.BeginInvoke(Show);

    private void Show()
    {
        var state = _host.Connection.State;
        var text = Describe(state);
        Message.Text = text;
        Message.ToolTip = state == HostState.Down ? _host.Connection.LastError : null;
        Spinner.Visibility = state == HostState.Restarting ? Visibility.Visible : Visibility.Collapsed;
        Strip.SetResourceReference(Border.BorderBrushProperty, state == HostState.Down ? "MaBad" : "MaWarn");
        Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
