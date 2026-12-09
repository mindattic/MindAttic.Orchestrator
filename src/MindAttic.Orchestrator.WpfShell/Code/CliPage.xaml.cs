using System.Windows;
using System.Windows.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;
using MindAttic.Orchestrator.WpfShell.Terminal;

namespace MindAttic.Orchestrator.WpfShell.Code;

/// <summary>
/// cli/{tabId} (M.ORCH-T4375), as Electron's CliPage.tsx: a terminal tab of the tabs slice shows its
/// <see cref="TerminalView"/> attached to the session of that id, a chat tab its title over its login, repo and status, and an
/// id no open CLI has says so. One page serves every CLI route: each CLI opened here keeps its view, attached and hidden,
/// while another is shown, and a view is dropped once its tab leaves the slice or the window closes. Its login's
/// <see cref="Tabs.LoginTabs"/> strip runs along the top (M.ORCH-T4471).
/// </summary>
public partial class CliPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly SliceViewModel<TabsSlice> _tabs;
    private readonly Dictionary<string, TerminalView> _views = new(StringComparer.Ordinal);
    private string _tabId = "";
    private TerminalView? _shown;
    private bool _following;

    public CliPage()
    {
        InitializeComponent();
        _tabs = new SliceViewModel<TabsSlice>(_app.Host.Client, OrchestratorStatePaths.Tabs, Dispatcher);
        _tabs.PropertyChanged += (_, _) => Update();
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } window) return;
            window.Closed -= OnWindowClosed;
            window.Closed += OnWindowClosed;
            if (_following) return;
            _following = true;
            TermFocus.Follow(window, () => _shown);
        };
    }

    /// <summary>Shows the CLI of that tab id.</summary>
    public void Show(string tabId)
    {
        _tabId = tabId;
        Strip.ShowCli(tabId);
        Update();
        TermFocus.PinSoon(_shown);
    }

    private void Update()
    {
        var tabs = _tabs.Value;
        if (tabs is not null) DropClosed(tabs);
        var login = tabs?.Logins.FirstOrDefault(entry => entry.Tabs.Any(tab => tab.Id == _tabId));
        var tab = login?.Tabs.First(entry => entry.Id == _tabId);
        var shown = tab is { Kind: TabKind.Terminal } ? ViewFor(tab.Id) : null;
        foreach (var view in _views.Values) view.Visibility = ReferenceEquals(view, shown) ? Visibility.Visible : Visibility.Hidden;
        _shown = shown;
        Empty.Visibility = shown is null ? Visibility.Visible : Visibility.Collapsed;
        if (shown is not null) return;
        if (tabs is null)
        {
            Empty.Title = "MindAttic Orchestrator";
            Empty.Description = "Connecting to the backend...";
        }
        else if (tab is not null && login is not null)
        {
            Empty.Title = tab.Title;
            Empty.Description = string.Join(" · ", new[] { login.Login, tab.Repo, tab.Status.ToString().ToLowerInvariant() }.Where(part => !string.IsNullOrEmpty(part)));
        }
        else
        {
            Empty.Title = "No such CLI";
            Empty.Description = $"No open CLI has the id {_tabId}.";
        }
    }

    private TerminalView ViewFor(string sessionId)
    {
        if (_views.TryGetValue(sessionId, out var view)) return view;
        view = new TerminalView(_app.Host.Connection, sessionId, () => RestartSession(sessionId));
        _views.Add(sessionId, view);
        Views.Children.Add(view);
        return view;
    }

    /// <summary>Restart session over a CLI's terminal: cmd.tab.restart behind Restart session?, as Electron's TerminalPage.tsx.</summary>
    private void RestartSession(string sessionId)
    {
        if (_tabs.Value?.Logins.SelectMany(login => login.Tabs).FirstOrDefault(tab => tab.Id == sessionId) is { } tab) Tabs.TabActions.Restart(this, tab);
    }

    /// <summary>Drops the view of every CLI no longer in the slice; its session is already gone.</summary>
    private void DropClosed(TabsSlice tabs)
    {
        var open = tabs.Logins.SelectMany(login => login.Tabs).Select(tab => tab.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _views.Keys.Where(id => !open.Contains(id)).ToList()) Release(id);
    }

    private void Release(string id)
    {
        var view = _views[id];
        _views.Remove(id);
        view.Dispose();
        Views.Children.Remove(view);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _tabs.Dispose();
        Strip.Dispose();
        foreach (var id in _views.Keys.ToList()) Release(id);
    }
}

/// <summary>Registers the one <see cref="CliPage"/> every cli/{tabId} route shows, made when the first is.</summary>
public sealed class CliPageModule : IShellModule
{
    private CliPage? _page;

    public void Register(ShellRegistry registry) =>
        registry.Page<OrchestratorRoute.Cli>(route =>
        {
            _page ??= new CliPage();
            _page.Show(route.TabId);
            return _page;
        });
}
