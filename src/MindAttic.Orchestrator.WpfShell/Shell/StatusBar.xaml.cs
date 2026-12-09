using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client.Hosting;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Hosting;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// The window's status bar (M.ORCH-T4460): the modules' status items by side and order, as Electron lays out
/// app\statusItems.ts, the connection text (<see cref="ShellHost.StatusText"/>), the connected members from the hostStats
/// slice in HostStats.tsx's wording, and a polite live region a screen reader reads when <see cref="Announce"/> is given a
/// line. Losing the connection and getting it back are announced.
/// </summary>
public partial class StatusBar : UserControl
{
    private readonly ShellHost _host = ((App)Application.Current).Host;
    private SliceViewModel<HostStatsSlice>? _stats;
    private Window? _window;
    private bool _lost;

    public StatusBar()
    {
        InitializeComponent();
        var modules = ((App)Application.Current).Modules;
        foreach (var item in modules.CreateStatusItems(StatusSide.Start)) StartItems.Children.Add(item);
        foreach (var item in modules.CreateStatusItems(StatusSide.End)) EndItems.Children.Add(item);
        ConnectionStatus.Text = _host.StatusText();
        Loaded += OnLoaded;
    }

    /// <summary>"Connected: Ryan, Amy", as the Resources card in HostStats.tsx; empty when nobody is.</summary>
    public static string DescribeMembers(HostStatsSlice? stats) =>
        stats is { ConnectedMembers.Count: > 0 } ? $"Connected: {string.Join(", ", stats.ConnectedMembers)}" : "";

    /// <summary>Has a screen reader read the line, without moving focus. Call on the UI thread.</summary>
    public void Announce(string text)
    {
        LiveRegion.Text = text;
        UIElementAutomationPeer.FromElement(LiveRegion)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null || Window.GetWindow(this) is not { } window) return;
        _window = window;
        _stats = new SliceViewModel<HostStatsSlice>(_host.Client, OrchestratorStatePaths.HostStats, Dispatcher);
        _stats.PropertyChanged += (_, _) => ShowMembers();
        _host.Changed += OnHostChanged;
        window.Closed += (_, _) =>
        {
            _host.Changed -= OnHostChanged;
            _stats.Dispose();
        };
        ShowConnection();
    }

    private void OnHostChanged() => Dispatcher.BeginInvoke(ShowConnection);

    private void ShowConnection()
    {
        ConnectionStatus.Text = _host.StatusText();
        switch (_host.Connection.State)
        {
            case HostState.Restarting or HostState.Down when !_lost:
                _lost = true;
                Announce(ConnectionBanner.Describe(_host.Connection.State));
                break;
            case HostState.Running when _lost:
                _lost = false;
                Announce("Reconnected to the backend.");
                break;
        }
    }

    private void ShowMembers()
    {
        var text = DescribeMembers(_stats?.Value);
        if (text == Members.Content as string) return;
        Members.Content = text;
        Members.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
