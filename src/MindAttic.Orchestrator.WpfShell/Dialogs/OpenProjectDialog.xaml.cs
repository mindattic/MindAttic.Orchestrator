using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Dialogs;

/// <summary>
/// Open Project (M.ORCH-T4507), as Electron's OpenProjectDialog.tsx: a filter (3+ characters narrows by name), then a ticked
/// MaTree of General Prompt, a divider and the roster (the projects slice) grouped by "."; Add opens General Prompt and every
/// ticked repo on the login through cmd.project.open, on the provider picked (cmd.providers.list's default to start), and
/// Refresh reads the roster again through cmd.projects.refresh. A right click on a project cloned here offers Commit….
/// Slices are read and calls sent on pool threads; the UI thread only shows what came back.
/// </summary>
public partial class OpenProjectDialog : Window
{
    private static OpenProjectDialog? _open;

    private readonly OrchestratorClient _client = ((App)Application.Current).Host.Client;
    private readonly SliceViewModel<LoginsSlice> _logins;
    private readonly SliceViewModel<ProjectsSlice> _projects;
    private readonly string _email;
    private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
    private ProviderChoices? _choices;
    private string? _provider;
    private string? _shownNames;
    private string? _problem;
    private string? _error;
    private bool _refreshing;

    private OpenProjectDialog(string email)
    {
        _email = email;
        InitializeComponent();
        FilterBox.ToolTip = OpenProject.FilterTip;
        RefreshButton.ToolTip = OpenProject.RefreshTip;
        _logins = new SliceViewModel<LoginsSlice>(_client, OrchestratorStatePaths.Logins, Dispatcher);
        _projects = new SliceViewModel<ProjectsSlice>(_client, OrchestratorStatePaths.Projects, Dispatcher);
        _logins.PropertyChanged += (_, _) => Render();
        _projects.PropertyChanged += (_, _) => Render();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Closed += (_, _) =>
        {
            _logins.Dispose();
            _projects.Dispose();
            if (ReferenceEquals(_open, this)) _open = null;
        };
        Render();
        _ = Task.Run(async () =>
        {
            try
            {
                var choices = await _client.CallAsync<ProviderChoices>(OrchestratorMethodNames.CmdProvidersList, new CmdProvidersListParams()).ConfigureAwait(false);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _choices = choices;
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
    /// Shows Open Project for <paramref name="email"/> (a login menu's Open Project…), or for the login shown, else the first
    /// that can open one; brings the open one forward instead when it's up.
    /// </summary>
    public static void Open(string? email = null)
    {
        if (_open is { } shown)
        {
            shown.Activate();
            return;
        }
        _open = new OpenProjectDialog(email ?? "") { Owner = Application.Current.MainWindow };
        _open.Show();
    }

    private LoginCard? Login
    {
        get
        {
            var logins = _logins.Value?.Logins ?? [];
            var wanted = _email.Length > 0 ? _email : ((App)Application.Current).Navigator.Shown is OrchestratorRoute.Login shown ? shown.Email : "";
            return logins.FirstOrDefault(l => string.Equals(l.Email, wanted, StringComparison.OrdinalIgnoreCase))
                ?? logins.FirstOrDefault(l => l.Email == NewCli.DefaultLogin(logins));
        }
    }

    private string Provider => _provider ?? _choices?.Default ?? OpenProject.DefaultProvider;

    private IReadOnlyList<ProjectEntry> Repos => _projects.Value?.Projects ?? [];

    /// <summary>Fills the tree (again only when the rows shown change), the provider and model, and says why Add can't run.</summary>
    private void Render()
    {
        var login = Login;
        Hint.Text = OpenProject.Hint(login?.DisplayName);

        var shown = OpenProject.Filter(Repos, FilterBox.Text);
        var names = string.Join("\n", shown.Select(p => $"{p.Name}\t{p.NotCloned}"));
        if (names != _shownNames)
        {
            _shownNames = names;
            Fill(shown);
        }
        var roster = _projects.Value;
        Empty.Text = shown.Count == 0 ? OpenProject.EmptyText(Repos.Count, roster?.EmptyReason, roster?.Loaded ?? false) : "";
        Empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var providers = _choices?.Providers ?? [];
        ProviderBox.SetOptions(providers.Select(p => (p.Key, p.Name == p.Key ? p.Key : $"{p.Key} ({p.Name})", (string?)null)), Provider);
        var model = providers.FirstOrDefault(p => string.Equals(p.Key, Provider, StringComparison.OrdinalIgnoreCase))?.Model;
        ModelText.Text = string.IsNullOrEmpty(model) ? "The provider's default" : model;

        var picks = Repos.Count(r => _checked.Contains(r.Name)) + (_checked.Contains(OpenProject.GeneralPromptKey) ? 1 : 0);
        _problem = OpenProject.OpenProblem(login) ?? (picks == 0 ? "Tick a repo to open." : null);
        Problem.Text = _error ?? _problem ?? "";
        AddButton.IsEnabled = _problem is null;
        RefreshButton.IsEnabled = !_refreshing;
    }

    /// <summary>General Prompt, a divider and <paramref name="shown"/> grouped by ".", fully expanded, keeping every tick.</summary>
    private void Fill(IReadOnlyList<ProjectEntry> shown)
    {
        var general = new MaTreeNode("General Prompt", OpenProject.GeneralPromptKey, isLeaf: true);
        var nodes = new List<MaTreeNode> { general, MaTreeNode.Divider() };
        nodes.AddRange(MaTreeNode.GroupByDelimiter(shown, p => p.Name));
        foreach (var node in nodes) Prepare(node);
        Tree.ItemsSource = nodes;
    }

    private void Prepare(MaTreeNode node)
    {
        if (node.IsDivider) return;
        if (node.IsLeaf)
        {
            node.IsChecked = _checked.Contains(node.Key);
            node.PropertyChanged += OnNodeChanged;
            return;
        }
        node.IsExpanded = true;
        foreach (var child in node.Children) Prepare(child);
    }

    private void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MaTreeNode node || e.PropertyName != nameof(MaTreeNode.IsChecked)) return;
        if (node.IsChecked) _checked.Add(node.Key);
        else _checked.Remove(node.Key);
        _error = null;
        Render();
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized && _logins is not null) Render();
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProviderBox.Value is not { } provider || provider == Provider) return;
        _provider = provider;
        Render();
    }

    /// <summary>Commit… on a project cloned here, as WPF's OnTreeRightClick; nothing on a group, General Prompt or one not cloned.</summary>
    private void OnTreeRightClick(object sender, MouseButtonEventArgs e)
    {
        var item = e.OriginalSource as DependencyObject;
        while (item is not null and not TreeViewItem) item = VisualTreeHelper.GetParent(item);
        if (item is not TreeViewItem { DataContext: MaTreeNode { IsLeaf: true, Tag: ProjectEntry { NotCloned: false } project } }) return;
        var commit = new MenuItem { Header = "Commit…", IsEnabled = OpenProject.CanCommit, ToolTip = OpenProject.Tip(project) };
        commit.SetResourceReference(StyleProperty, "MaDropdownMenuItem");
        commit.Click += (_, _) => OpenProject.Commit(project.Name);
        var menu = new ContextMenu { Items = { commit }, PlacementTarget = (UIElement)item, IsOpen = true };
        menu.SetResourceReference(StyleProperty, "MaDropdownMenu");
        e.Handled = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>Reads the roster again for the login (cmd.projects.refresh) on a pool thread.</summary>
    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _refreshing = true;
        Render();
        var login = Login?.Email;
        _ = Task.Run(async () =>
        {
            string? failed = null;
            try
            {
                await _client.CallAsync<System.Text.Json.JsonElement>(OrchestratorMethodNames.CmdProjectsRefresh, new CmdProjectsRefreshParams(login)).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failed = error.Message;
            }
            _ = Dispatcher.BeginInvoke(() =>
            {
                _refreshing = false;
                _error = failed;
                Render();
            });
        });
    }

    /// <summary>Closes, then opens General Prompt and each ticked repo in turn on a pool thread; one that didn't start says so.</summary>
    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (_problem is not null || Login is not { } login) return;
        var calls = OpenProject.Calls(login.Email, Repos.Where(r => _checked.Contains(r.Name)), _checked.Contains(OpenProject.GeneralPromptKey), Provider);
        Close();
        _ = Task.Run(async () =>
        {
            foreach (var call in calls)
            {
                string? failed;
                try
                {
                    var started = await _client.CallAsync<bool>(OrchestratorMethodNames.CmdProjectOpen, call).ConfigureAwait(false);
                    failed = started ? null : $"{call.Repo ?? "General Prompt"} didn't start; the log says why.";
                }
                catch (Exception error)
                {
                    failed = error.Message;
                }
                if (failed is null) continue;
                _ = Application.Current?.Dispatcher.BeginInvoke(() =>
                    MaMessageBox.Show(Application.Current.MainWindow, failed, "Open Project", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
    }
}
