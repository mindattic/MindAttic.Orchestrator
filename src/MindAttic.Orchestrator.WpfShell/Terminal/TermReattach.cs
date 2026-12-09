using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Hosting;

namespace MindAttic.Orchestrator.WpfShell.Terminal;

/// <summary>
/// What sits over a terminal, as Electron's TerminalPage.tsx: while the stream isn't open, a badge saying why (connecting,
/// no host for the session, the backend down, dropped, the CLI exited) with Reconnect beside it once it waits or has exited;
/// under it the bar's Restart session. The stream attaches again by itself with termConnection.ts's backoff, and at once when
/// UiHost is connected again after a restart, redrawing from the replay; a CLI that exited is attached again only by
/// Reconnect. Disposing it stops listening to the host.
/// </summary>
internal sealed class TermReattach : StackPanel, IDisposable
{
    /// <summary>What Restart session does, as Electron's TerminalPage.tsx.</summary>
    private const string RestartTip = "Restart this CLI on the same login, resuming the same session at its next idle point";

    private readonly HostConnection _host;
    private readonly TermStreamConnection _connection;
    private readonly MaBadge _badge = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly MaButton _reconnect = new() { Content = "Reconnect", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
    private readonly StackPanel _status = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };

    public TermReattach(HostConnection host, TermStreamConnection connection, Action? restart)
    {
        _host = host;
        _connection = connection;
        AutomationProperties.SetAutomationId(_badge, "TerminalStatus");
        AutomationProperties.SetName(_reconnect, "Reconnect");
        _reconnect.Click += (_, _) => _connection.Reconnect();
        _status.Children.Add(_badge);
        _status.Children.Add(_reconnect);
        Children.Add(_status);
        if (restart is not null)
        {
            var button = new MaButton { Content = "Restart session", ToolTip = RestartTip, Padding = new Thickness(10, 2, 10, 2) };
            AutomationProperties.SetName(button, "Restart session");
            button.Click += (_, _) => restart();
            Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 4), Children = { button } });
        }
        _connection.StateChanged += Show;
        _host.StateChanged += OnHostState;
        Show(_connection.State);
    }

    private void Show(TermState state)
    {
        var text = state.Describe();
        _badge.Content = text;
        AutomationProperties.SetName(_badge, text ?? "");
        _badge.SetResourceReference(Control.ForegroundProperty, state.Kind switch
        {
            TermStateKind.Connecting => "MaAccent",
            TermStateKind.Exited => "MaMuted",
            _ when state.RetryMs < 0 => "MaBad",
            _ => "MaWarn",
        });
        _status.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _reconnect.Visibility = state.Kind is TermStateKind.Waiting or TermStateKind.Exited ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Any thread: UiHost is connected again, so a stream waiting out its backoff attaches now.</summary>
    private void OnHostState(HostState state)
    {
        if (state != HostState.Running) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_connection.State is { Kind: TermStateKind.Waiting, RetryMs: >= 0 }) _connection.Reconnect();
        });
    }

    public void Dispose()
    {
        _host.StateChanged -= OnHostState;
        _connection.StateChanged -= Show;
    }
}
