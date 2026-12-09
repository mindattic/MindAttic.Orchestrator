using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Dialogs;

/// <summary>
/// New CLI (M.ORCH-T4505), as Electron's NewCliDialog.tsx: a login (never the API key unless picked), a provider and its model
/// from cmd.cli.providers, a repo or a folder's full path, chat or terminal for Claude, elevation and an opening prompt; Start
/// runs cmd.cli.new and closes, and its tab docks once its host registers. Another online mesh machine can be picked: its
/// gateway starts the CLI there, and a refusal from it shows in the footer. Slices are read and calls sent on pool threads;
/// the UI thread only shows what came back.
/// </summary>
public partial class NewCliDialog : Window
{
    private static NewCliDialog? _open;

    private readonly OrchestratorClient _client = ((App)Application.Current).Host.Client;
    private readonly SliceViewModel<LoginsSlice> _logins;
    private readonly SliceViewModel<ReposSlice> _repos;
    private readonly SliceViewModel<SidebarSlice> _sidebar;
    private IReadOnlyList<CliProvider> _providers = [];
    private NewCliPicks _picks;
    private NewCliForm? _form;
    private string? _problem;
    private string? _error;
    private bool _starting;
    private bool _showing;

    private NewCliDialog(NewCliPicks picks)
    {
        _picks = picks;
        InitializeComponent();
        _logins = new SliceViewModel<LoginsSlice>(_client, OrchestratorStatePaths.Logins, Dispatcher);
        _repos = new SliceViewModel<ReposSlice>(_client, OrchestratorStatePaths.Repos, Dispatcher);
        _sidebar = new SliceViewModel<SidebarSlice>(_client, OrchestratorStatePaths.Sidebar, Dispatcher);
        _logins.PropertyChanged += (_, _) => Render();
        _repos.PropertyChanged += (_, _) => Render();
        _sidebar.PropertyChanged += (_, _) => Render();
        RepoBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnRepoChanged));
        Closed += (_, _) =>
        {
            _logins.Dispose();
            _repos.Dispose();
            _sidebar.Dispose();
            if (ReferenceEquals(_open, this)) _open = null;
        };
        Render();
        _ = Task.Run(async () =>
        {
            try
            {
                var providers = await _client.CallAsync<IReadOnlyList<CliProvider>>(OrchestratorMethodNames.CmdCliProviders, new CmdCliProvidersParams()).ConfigureAwait(false);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _providers = providers ?? [];
                    Render();
                });
            }
            catch (Exception error)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _error = error.Message;
                    Render();
                });
            }
        });
    }

    /// <summary>
    /// Shows New CLI over the main window, or brings the open one forward. <paramref name="login"/> starts it on that login and
    /// <paramref name="machine"/> on that mesh node (a login's + Add); null is the default login on this machine.
    /// </summary>
    public static void Open(string? login = null, string? machine = null)
    {
        if (_open is { } shown)
        {
            shown.Activate();
            return;
        }
        _open = new NewCliDialog(new NewCliPicks(Login: login, Machine: machine)) { Owner = Application.Current.MainWindow };
        _open.Show();
    }

    private IReadOnlyList<LoginCard> Logins => NewCli.LoginChoices(_logins.Value?.Logins ?? []);

    private IReadOnlyList<SidebarMachine> Peers => NewCli.PeerMachines(_sidebar.Value?.Machines ?? []);

    /// <summary>Fills every row from the picks and the slices, and says why Start can't run.</summary>
    private void Render()
    {
        if (_showing) return;
        _showing = true;
        try
        {
            var logins = Logins;
            var peers = Peers;
            var form = NewCli.Resolve(_picks, logins, _providers);
            var peer = form.Machine is null ? null : peers.FirstOrDefault(m => m.NodeId == form.Machine);
            _form = form;
            _problem = form.Machine is not null
                ? peer is null ? "That machine isn't online." : NewCli.PeerFormProblem(form, peer)
                : NewCli.FormProblem(form, logins);

            var machineRow = peers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MachineLabel.Visibility = MachineRow.Visibility = machineRow;
            MachineBox.SetOptions([("", "This machine", null), .. peers.Select(m => (m.NodeId, m.Name, (string?)null))], form.Machine ?? "");
            MachineHint.Visibility = peer is null ? Visibility.Collapsed : Visibility.Visible;

            LoginBox.SetOptions(peer is not null
                ? peer.Logins.Select(l => (l.Email, l.Name == l.Email ? l.Email : $"{l.Name} ({l.Email})", NewCli.PeerLoginProblem(l, peer)))
                : logins.Select(l => (l.Email, l.DisplayName == l.Email ? l.Email : $"{l.DisplayName} ({l.Email})", NewCli.LoginProblem(l))),
                form.Login);
            LoginHint.Visibility = NewCli.IsApiKey(form.Login) ? Visibility.Visible : Visibility.Collapsed;

            ProviderBox.SetOptions(_providers.Select(p => (p.Key, p.Name, (string?)null)), form.Provider);
            ModelBox.SetOptions([("", "The provider's default", null), .. NewCli.ModelsFor(_providers, form.Provider).Select(m => (m, m, (string?)null))], form.Model);
            RepoBox.SetOptions((_repos.Value?.Repos ?? []).Select(r => (r.Name, r.Name, (string?)null)), form.Repo);
            if (RepoBox.Text != form.Repo) RepoBox.Text = form.Repo;

            TerminalPick.IsChecked = form.Kind == CliPageKind.Terminal;
            ChatPick.IsChecked = form.Kind == CliPageKind.Chat;
            ChatPick.IsEnabled = NewCli.SupportsChat(form.Provider) && peer is null;
            ElevatedBox.IsChecked = form.Elevated;
            ElevatedBox.IsEnabled = peer is null;

            Problem.Text = _error ?? _problem ?? "";
            StartButton.IsEnabled = _problem is null && !_starting;
        }
        finally
        {
            _showing = false;
        }
    }

    private void Pick(NewCliPicks picks)
    {
        if (_showing) return;
        _picks = picks;
        _error = null;
        Render();
    }

    private void OnMachineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_showing || MachineBox.Value is not { } nodeId) return;
        var machine = Peers.FirstOrDefault(m => m.NodeId == nodeId);
        Pick(_picks with
        {
            Machine = machine?.NodeId,
            Login = machine is null ? null : NewCli.DefaultPeerLogin(machine, _picks.Login),
            Kind = machine is null ? _picks.Kind : CliPageKind.Terminal,
            Elevated = machine is null && _picks.Elevated,
        });
    }

    private void OnLoginChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LoginBox.Value is { } login) Pick(_picks with { Login = login });
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProviderBox.Value is { } provider) Pick(_picks with { Provider = provider, Model = null });
    }

    private void OnModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelBox.Value is { } model) Pick(_picks with { Model = model });
    }

    private void OnRepoChanged(object sender, TextChangedEventArgs e)
    {
        if (RepoBox.Text != _picks.Repo) Pick(_picks with { Repo = RepoBox.Text });
    }

    private void OnPageChanged(object sender, RoutedEventArgs e) =>
        Pick(_picks with { Kind = ChatPick.IsChecked == true ? CliPageKind.Chat : CliPageKind.Terminal });

    private void OnElevatedClick(object sender, RoutedEventArgs e) => Pick(_picks with { Elevated = ElevatedBox.IsChecked == true });

    private void OnPromptChanged(object sender, TextChangedEventArgs e) => Pick(_picks with { Prompt = PromptBox.Text });

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>Sends cmd.cli.new on a pool thread; closes when it started, else says why in the footer and stays open.</summary>
    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (_problem is not null || _starting || _form is not { } form) return;
        _starting = true;
        _error = null;
        Render();
        var repo = form.Repo.Trim();
        _ = Task.Run(async () =>
        {
            string? failed;
            try
            {
                var started = await _client.CallAsync<bool>(OrchestratorMethodNames.CmdCliNew, NewCli.Params(form)).ConfigureAwait(false);
                failed = started ? null : $"{repo} didn't start; the log says why.";
            }
            catch (Exception error)
            {
                failed = error.Message;
            }
            _ = Dispatcher.BeginInvoke(() =>
            {
                _starting = false;
                if (failed is null)
                {
                    Close();
                    return;
                }
                _error = failed;
                Render();
            });
        });
    }
}
