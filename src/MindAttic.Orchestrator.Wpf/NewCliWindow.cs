using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Wpf.ViewModels;

namespace MindAttic.Orchestrator.Wpf;

/// <summary>
/// New CLI (M.ORCH-T3489): pick the machine (this one, then every mesh member the sidebar lists, an offline one greyed with
/// why), the login signed in there and a repo from the roster's tree (<see cref="MainViewModel.ProjectTree"/>), then Start.
/// Styled like <see cref="OpenProjectWindow"/>. The picks live in <see cref="NewCliViewModel"/>; Start hands the chosen
/// login's tab and repo to <c>start</c>, the path Open Project uses, and only this machine is wired so far.
/// </summary>
internal sealed class NewCliWindow : Window
{
    private readonly NewCliViewModel model;
    private readonly Action<MainViewModel, RosterProject> start;
    private readonly Button startButton = new() { Content = "_Start", IsDefault = true, IsEnabled = false };
    private readonly MaTree projectTree = new();
    private readonly TextBox projectFilter = new() { MinWidth = 140 };
    private readonly TextBlock noProjects = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<RosterProject> allProjects = [];

    internal NewCliWindow(NewCliViewModel model, IReadOnlyList<ProjectNode> tree, Action<MainViewModel, RosterProject> start)
    {
        this.model = model;
        this.start = start;
        DataContext = model;
        Title = "New CLI";
        Width = 480;
        Height = 660;
        MinWidth = 380;
        MinHeight = 420;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaWindow.SetThemedTitleBar(this, true);
        SetResourceReference(BackgroundProperty, "MaChrome");
        SetResourceReference(ForegroundProperty, "MaText");

        var machine = Picker(nameof(NewCliViewModel.Machines), nameof(NewCliViewModel.SelectedMachine), "Machine", "Pick a machine");
        var login = Picker(nameof(NewCliViewModel.Logins), nameof(NewCliViewModel.SelectedLogin), "Login", "No login signed in there");
        var picks = new Grid();
        picks.SetResourceReference(MarginProperty, "SpaceBS");
        picks.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        picks.ColumnDefinitions.Add(new ColumnDefinition());
        AddRow(picks, 0, "_Machine", machine);
        AddRow(picks, 1, "_Login", login);

        projectFilter.SetResourceReference(StyleProperty, "MaTextBox");
        MaTextBox.SetPlaceholder(projectFilter, "Filter…");
        projectFilter.ToolTip = "3 or more characters narrows the list to repos whose name contains it (case-insensitive)";
        AutomationProperties.SetName(projectFilter, "Filter repos");
        projectFilter.VerticalAlignment = VerticalAlignment.Center;
        projectFilter.SetResourceReference(MarginProperty, "SpaceLS");
        projectFilter.TextChanged += (_, _) => FillProjects();

        var repoLabel = new Label { Content = "_Repo", Target = projectTree, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        repoLabel.SetResourceReference(ForegroundProperty, "MaText");
        var header = new DockPanel();
        header.SetResourceReference(MarginProperty, "SpaceBXS");
        DockPanel.SetDock(projectFilter, Dock.Right);
        header.Children.Add(projectFilter);
        header.Children.Add(repoLabel);

        AutomationProperties.SetName(projectTree, "Repo");
        projectTree.LeafSelected += (_, _) => UpdateStart();
        projectTree.MouseDoubleClick += (_, e) => { if (startButton.IsEnabled) { e.Handled = true; Start(); } };
        noProjects.SetResourceReference(StyleProperty, "MaMutedText");
        var list = new StackPanel();
        list.Children.Add(projectTree);
        list.Children.Add(noProjects);
        var scroll = new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        problem.SetResourceReference(StyleProperty, "MaMutedText");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(problem, "Why Start is unavailable");

        startButton.SetResourceReference(StyleProperty, "MaPrimaryButton");
        startButton.ToolTip = "Starts a CLI in the picked repo on the picked login";
        AutomationProperties.SetName(startButton, "Start the CLI");
        startButton.Click += (_, _) => Start();
        var cancel = new Button { Content = "_Cancel", IsCancel = true };
        cancel.SetResourceReference(StyleProperty, "MaButton");
        cancel.SetResourceReference(MarginProperty, "SpaceRS");
        AutomationProperties.SetName(cancel, "Cancel");
        cancel.Click += (_, _) => Close();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(cancel);
        buttons.Children.Add(startButton);
        var footer = new DockPanel();
        footer.SetResourceReference(MarginProperty, "SpaceTS");
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(problem);

        var top = new StackPanel();
        top.Children.Add(picks);
        top.Children.Add(header);
        var panel = new DockPanel();
        panel.SetResourceReference(MarginProperty, "SpaceL");
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(footer);
        panel.Children.Add(scroll);
        Content = panel;

        model.PropertyChanged += OnModelChanged;
        Closed += (_, _) => model.PropertyChanged -= OnModelChanged;

        allProjects = Leaves(tree).ToList();
        FillProjects();
        if (tree.Count == 0)
        {
            noProjects.Text = "Reading the roster from GitHub…";
            Loaded += async (_, _) =>
            {
                try { await MainViewModel.RefreshProjectsAsync(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { OrchestratorLog.For("Dashboard").Warning("New CLI: reading the roster failed: {Error}", ex.Message); }
                allProjects = Leaves(MainViewModel.ProjectTree ?? []).ToList();
                FillProjects();
            };
        }
        UpdateStart();
        Loaded += (_, _) => machine.Focus();
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NewCliViewModel.Problem)) UpdateStart();
    }

    private static MaPicker Picker(string items, string selected, string name, string placeholder)
    {
        var picker = new MaPicker
        {
            DisplayMemberPath = nameof(NewCliMachine.Text), TrailingMemberPath = nameof(NewCliMachine.Why), Placeholder = placeholder,
            VerticalAlignment = VerticalAlignment.Center,
        };
        picker.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(items));
        picker.SetBinding(Selector.SelectedItemProperty, new Binding(selected) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(picker, name);
        var item = new Style(typeof(MaPickerItem), Application.Current?.TryFindResource(typeof(MaPickerItem)) as Style);
        item.Setters.Add(new Setter(OpacityProperty, new Binding(nameof(NewCliMachine.Opacity))));
        item.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(NewCliMachine.ToolTip))));
        item.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(NewCliMachine.Text))));
        item.Setters.Add(new Setter(AutomationProperties.HelpTextProperty, new Binding(nameof(NewCliMachine.Why))));
        picker.ItemContainerStyle = item;
        return picker;
    }

    private static void AddRow(Grid grid, int row, string label, Control control)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new Label { Content = label, Target = control, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 0, 8, 0) };
        text.SetResourceReference(ForegroundProperty, "MaText");
        Grid.SetRow(text, row);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        if (row > 0) control.Margin = new Thickness(0, 6, 0, 0);
        grid.Children.Add(text);
        grid.Children.Add(control);
    }

    /// <summary>Rebuilds the tree from <see cref="allProjects"/> narrowed by the filter (3+ characters: a case-insensitive
    /// Contains on the name), fully expanded, as <see cref="OpenProjectWindow"/> does.</summary>
    private void FillProjects()
    {
        var filter = projectFilter.Text.Trim();
        var filtered = filter.Length >= 3
            ? allProjects.Where(p => p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList()
            : allProjects;
        noProjects.Text = allProjects.Count == 0 ? ProjectRoster.EmptyReason() : "No repo matches that filter";
        noProjects.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var roots = MaTreeNode.GroupByDelimiter(filtered, p => p.Label);
        Expand(roots);
        projectTree.ItemsSource = roots;
        UpdateStart();
    }

    private static void Expand(IEnumerable<MaTreeNode> nodes)
    {
        foreach (var node in nodes.Where(n => !n.IsLeaf))
        {
            node.IsExpanded = true;
            Expand(node.Children);
        }
    }

    private RosterProject? Repo => projectTree.SelectedLeaf?.Tag as RosterProject;

    private void UpdateStart()
    {
        var why = model.Problem ?? (Repo is null ? "Pick a repo." : null);
        problem.Text = why ?? "";
        startButton.IsEnabled = why is null;
    }

    private void Start()
    {
        if (model.StartTab is not { } tab || Repo is not { } repo) return;
        new NewCliChoice(model.SelectedMachine?.Key, model.SelectedLogin?.Login).Save();
        Close();
        start(tab, repo);
    }

    private static IEnumerable<RosterProject> Leaves(IEnumerable<ProjectNode> nodes) =>
        nodes.SelectMany<ProjectNode, RosterProject>(n => n switch { ProjectLeaf l => [l.Project], ProjectBranch b => Leaves(b.Children), _ => [] });
}
