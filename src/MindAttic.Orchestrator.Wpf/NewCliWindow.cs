using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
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
/// login's tab and repo to <c>start</c>, the path Open Project uses. On a mesh machine (M.ORCH-T3490) Start goes through
/// <c>startOnPeer</c> (<see cref="MainViewModel.StartOnPeerAsync"/>) with an optional opening prompt of up to the Vault's
/// Gateway.MaxStartPromptChars; the dialog says "Starting on &lt;machine&gt;..." while it answers, then closes once the CLI
/// starts (its tab opens) or shows that machine's refusal.
/// </summary>
internal sealed class NewCliWindow : Window
{
    private readonly NewCliViewModel model;
    private readonly Action<MainViewModel, RosterProject> start;
    private readonly Func<string, string, string, string?, Task<PeerStart>> startOnPeer;
    private readonly int maxPromptChars;
    private readonly TextBox promptBox = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, MaxHeight = 120,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBlock promptCount = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock peerHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel peerPanel = new();
    private readonly List<UIElement> inputs = [];
    private string? status;
    private bool busy;
    private bool closed;
    private readonly Button cancel = new() { Content = "_Cancel", IsCancel = true };
    private readonly Button startButton = new() { Content = "_Start", IsDefault = true, IsEnabled = false };
    private readonly MaTree projectTree = new();
    private readonly TextBox projectFilter = new() { MinWidth = 140 };
    private readonly TextBlock noProjects = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<RosterProject> allProjects = [];

    internal NewCliWindow(NewCliViewModel model, IReadOnlyList<ProjectNode> tree, Action<MainViewModel, RosterProject> start,
        Func<string, string, string, string?, Task<PeerStart>> startOnPeer, int maxPromptChars)
    {
        this.model = model;
        this.start = start;
        this.startOnPeer = startOnPeer;
        this.maxPromptChars = Math.Max(1, maxPromptChars);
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
        projectTree.LeafSelected += (_, _) => { if (!busy) status = null; UpdateStart(); };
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
        AutomationProperties.SetHelpText(problem, "Start status");

        promptBox.SetResourceReference(StyleProperty, "MaTextBox");
        promptBox.MaxLength = this.maxPromptChars;
        MaTextBox.SetPlaceholder(promptBox, "Optional, for example /allocate");
        promptBox.ToolTip = $"Sent to the new CLI as its first prompt, up to {this.maxPromptChars:N0} characters (the Vault's Gateway.MaxStartPromptChars)";
        AutomationProperties.SetName(promptBox, "Opening prompt");
        promptBox.TextChanged += (_, _) => CountPrompt();
        var promptLabel = new Label { Content = "Opening _prompt", Target = promptBox, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Bottom };
        promptLabel.SetResourceReference(ForegroundProperty, "MaText");
        promptCount.SetResourceReference(StyleProperty, "MaMutedText");
        AutomationProperties.SetHelpText(promptCount, "Opening prompt length");
        var promptHeader = new DockPanel();
        promptHeader.SetResourceReference(MarginProperty, "SpaceBXS");
        DockPanel.SetDock(promptCount, Dock.Right);
        promptHeader.Children.Add(promptCount);
        promptHeader.Children.Add(promptLabel);
        peerHint.SetResourceReference(StyleProperty, "MaMutedText");
        peerHint.SetResourceReference(MarginProperty, "SpaceBXS");
        peerPanel.SetResourceReference(MarginProperty, "SpaceTS");
        peerPanel.Children.Add(peerHint);
        peerPanel.Children.Add(promptHeader);
        peerPanel.Children.Add(promptBox);
        CountPrompt();

        startButton.SetResourceReference(StyleProperty, "MaPrimaryButton");
        startButton.ToolTip = "Starts a CLI in the picked repo on the picked login";
        AutomationProperties.SetName(startButton, "Start the CLI");
        startButton.Click += (_, _) => Start();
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
        DockPanel.SetDock(peerPanel, Dock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(footer);
        panel.Children.Add(peerPanel);
        panel.Children.Add(scroll);
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Local);
        KeyboardNavigation.SetTabIndex(top, 0);
        KeyboardNavigation.SetTabIndex(scroll, 1);
        KeyboardNavigation.SetTabIndex(peerPanel, 2);
        KeyboardNavigation.SetTabIndex(footer, 3);
        Content = panel;
        inputs.AddRange([top, scroll, peerPanel]);

        model.PropertyChanged += OnModelChanged;
        Closed += (_, _) => { closed = true; model.PropertyChanged -= OnModelChanged; };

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
        Loaded += (_, _) =>
        {
            if (model.SelectedMachine is not null && model.SelectedLogin is not null && model.Problem is null) projectFilter.Focus();
            else machine.Focus();
        };
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(NewCliViewModel.Problem) or nameof(NewCliViewModel.IsPeer))) return;
        if (!busy) status = null;
        UpdateStart();
    }

    private void CountPrompt() => promptCount.Text = $"{promptBox.Text.Length:N0} / {maxPromptChars:N0}";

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

    /// <summary>Start's state and the line beside it: a running or refused peer start's <see cref="status"/> first, else why
    /// Start can't run yet. A peer pick shows the opening prompt and that a repo it lacks is cloned there.</summary>
    private void UpdateStart()
    {
        var why = model.Problem ?? (Repo is null ? "Pick a repo." : null);
        var said = status ?? why ?? "";
        var changed = problem.Text != said;
        problem.Text = said;
        if (changed && said.Length > 0)
            (UIElementAutomationPeer.FromElement(problem) ?? UIElementAutomationPeer.CreatePeerForElement(problem))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        startButton.IsEnabled = !busy && why is null;
        cancel.Content = busy ? "_Close" : "_Cancel";
        AutomationProperties.SetName(cancel, busy ? "Close" : "Cancel");
        cancel.ToolTip = busy && model.SelectedMachine is { } on
            ? $"The start keeps going on {on.Name}; its tab opens here and the sidebar line says how it went"
            : null;
        foreach (var input in inputs) input.IsEnabled = !busy;
        peerPanel.Visibility = model.IsPeer ? Visibility.Visible : Visibility.Collapsed;
        if (model.SelectedMachine is { IsHere: false } peer)
            peerHint.Text = $"{peer.Name} clones the repo first if it doesn't have it.";
        startButton.ToolTip = model.IsPeer && model.SelectedMachine is { } m
            ? $"Starts a CLI in the picked repo on the picked login on {m.Name}; it opens here as a tab"
            : "Starts a CLI in the picked repo on the picked login";
    }

    private async void Start()
    {
        if (busy || Repo is not { } repo) return;
        if (!model.IsPeer)
        {
            if (model.StartTab is not { } tab) return;
            var here = new NewCliChoice(model.SelectedMachine?.Key, model.SelectedLogin?.Login);
            _ = Task.Run(here.Save);
            Close();
            start(tab, repo);
            return;
        }
        if (model.Problem is not null || model.SelectedMachine is not { } machine || model.SelectedLogin is not { } login) return;
        var choice = new NewCliChoice(machine.Key, login.Login);
        _ = Task.Run(choice.Save);
        var prompt = promptBox.Text.Trim();
        busy = true;
        status = $"Starting on {machine.Name}... Close leaves it running; its tab opens here and the sidebar line says how it went.";
        UpdateStart();
        PeerStart answer;
        try { answer = await startOnPeer(machine.Key, login.Login, repo.Name, prompt.Length > 0 ? prompt : null); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { answer = new(1, ex.Message); }
        busy = false;
        if (closed) return;
        if (answer.ExitCode == 0) { Close(); return; }
        OrchestratorLog.For("Dashboard").Warning("New CLI: {Machine:l} refused {Repo:l} on {Login:l}: {Output:l}", machine.Name, repo.Name, login.Login, answer.Output);
        var said = answer.Output.Trim();
        status = $"{machine.Name} didn't start it: {(said.Length > 0 ? said : "it gave no reason.")}";
        UpdateStart();
        startButton.Focus();
    }

    private static IEnumerable<RosterProject> Leaves(IEnumerable<ProjectNode> nodes) =>
        nodes.SelectMany<ProjectNode, RosterProject>(n => n switch { ProjectLeaf l => [l.Project], ProjectBranch b => Leaves(b.Children), _ => [] });
}
