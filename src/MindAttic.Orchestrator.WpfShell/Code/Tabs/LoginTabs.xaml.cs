using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Code.Sidebar;
using MindAttic.Orchestrator.WpfShell.Slices;
using LoginTabsEntry = MindAttic.Orchestrator.Ui.Contract.LoginTabs;

namespace MindAttic.Orchestrator.WpfShell.Code.Tabs;

/// <summary>
/// One login's CLI tabs (M.ORCH-T4471), as Electron's tabs\LoginTabs.tsx over the tabs slice: each tab its status badge,
/// its name (blinking while the CLI waits on you, muted while it is disabled), its queued prompts and its own colour. A pick
/// or a right click opens that CLI, the shown tab is scrolled into view, a drag reorders through cmd.tabs.reorder, and the
/// waiting button opens the next CLI waiting on you. The strip is the routed CLI's login on cli/{tabId}, login {email} on
/// login/{email}, and absent when there is none. Each tab's close button, menu and double-clicked name are
/// <see cref="TabActions"/>' (M.ORCH-T4473).
/// </summary>
public partial class LoginTabs : UserControl, IDisposable
{
    private readonly App _app = (App)Application.Current;
    private readonly SliceViewModel<TabsSlice> _tabs;
    private readonly SliceViewModel<WaitingSlice> _waiting;
    private readonly SliceViewModel<PromptsSlice> _prompts;
    private readonly Dictionary<string, MaTabItem> _items = new(StringComparer.Ordinal);
    private string _email = "";
    private string? _tabId;
    private bool _updating;

    public LoginTabs()
    {
        InitializeComponent();
        _tabs = new SliceViewModel<TabsSlice>(_app.Host.Client, OrchestratorStatePaths.Tabs, Dispatcher);
        _waiting = new SliceViewModel<WaitingSlice>(_app.Host.Client, OrchestratorStatePaths.Waiting, Dispatcher);
        _prompts = new SliceViewModel<PromptsSlice>(_app.Host.Client, OrchestratorStatePaths.Prompts, Dispatcher);
        _tabs.PropertyChanged += (_, _) => Update();
        _waiting.PropertyChanged += (_, _) => UpdateWaiting();
        _prompts.PropertyChanged += (_, _) => Update();
    }

    /// <summary>The login whose strip shows; null until the tabs slice names it.</summary>
    public LoginTabsEntry? Entry { get; private set; }

    /// <summary>The strip's login changed or its tabs did.</summary>
    public event Action? EntryChanged;

    /// <summary>Shows the strip of the login that holds CLI <paramref name="tabId"/>, with it selected.</summary>
    public void ShowCli(string tabId)
    {
        _tabId = tabId;
        _email = "";
        Update();
    }

    /// <summary>Shows login <paramref name="email"/>'s strip with no CLI selected.</summary>
    public void ShowLogin(string email)
    {
        _tabId = null;
        _email = email;
        Update();
    }

    public void Dispose()
    {
        _tabs.Dispose();
        _waiting.Dispose();
        _prompts.Dispose();
    }

    private void Update()
    {
        var slice = _tabs.Value;
        Entry = _tabId is not null ? TabStrip.LoginOfTab(slice, _tabId) : TabStrip.LoginTabs(slice, _email);
        Visibility = Entry is null ? Visibility.Collapsed : Visibility.Visible;
        _updating = true;
        try
        {
            Sync(Entry?.Tabs ?? []);
            Strip.SetValue(AutomationProperties.NameProperty, Entry is null ? "CLIs" : $"{Entry.Login} CLIs");
            Select();
        }
        finally
        {
            _updating = false;
        }
        UpdateWaiting();
        EntryChanged?.Invoke();
    }

    /// <summary>Puts the strip's tabs in the slice's order, keeping the ones it already has so a drag in progress survives.</summary>
    private void Sync(IReadOnlyList<TabEntry> tabs)
    {
        var shown = tabs.Select(tab => tab.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _items.Keys.Where(id => !shown.Contains(id)).ToList())
        {
            Strip.Items.Remove(_items[id]);
            _items.Remove(id);
        }
        for (var index = 0; index < tabs.Count; index++)
        {
            var tab = tabs[index];
            if (!_items.TryGetValue(tab.Id, out var item))
            {
                item = NewItem(tab.Id);
                _items.Add(tab.Id, item);
            }
            Fill(item, tab);
            if (index < Strip.Items.Count && ReferenceEquals(Strip.Items[index], item)) continue;
            Strip.Items.Remove(item);
            Strip.Items.Insert(index, item);
        }
    }

    /// <summary>A tab with its close button (M.ORCH-T4473), its menu and a double click on its name to rename it.</summary>
    private MaTabItem NewItem(string tabId)
    {
        var item = new MaTabItem { DataContext = tabId };
        item.PreviewMouseRightButtonDown += OnRightButtonDown;
        var close = new Button { Content = "✕", Style = (Style)FindResource("MaToolButton"), Padding = new Thickness(4, 0, 4, 0), Focusable = false };
        close.Click += (_, e) =>
        {
            e.Handled = true;
            if (item.Tag is TabEntry tab) TabActions.AskClose(this, tab);
        };
        item.TrailingContent = close;
        item.ContextMenu = new ContextMenu { Style = (Style)FindResource("MaDropdownMenu") };
        item.ContextMenuOpening += (_, e) =>
        {
            if (item.Tag is not TabEntry tab)
            {
                e.Handled = true;
                return;
            }
            item.ContextMenu.Items.Clear();
            foreach (var entry in TabActions.MenuItems(this, tab)) item.ContextMenu.Items.Add(entry);
        };
        return item;
    }

    private void Fill(MaTabItem item, TabEntry tab)
    {
        item.Tag = tab;
        if (item.TrailingContent is Button close)
        {
            close.ToolTip = $"Close {tab.Title}";
            close.SetValue(AutomationProperties.NameProperty, $"Close {tab.Title}");
        }
        var badge = TabStrip.Badge(tab.Status);
        item.Status = badge?.Light;
        item.StatusLabel = badge?.Word;
        item.Trailing = TabStrip.QueueText(_prompts.Value, tab.Id);
        item.ToolTip = TabStrip.Tip(tab);
        item.SetValue(AutomationProperties.AutomationIdProperty, $"LoginTab_{tab.Id}");
        if (LoginCards.BrushOf(tab.Color) is { } accent) item.Accent = accent;
        else item.ClearValue(MaTabItem.AccentProperty);

        if (item.Header is not TextBlock label)
        {
            label = new TextBlock();
            label.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount != 2 || item.Tag is not TabEntry named) return;
                e.Handled = true;
                TabActions.Rename(this, named);
            };
            item.Header = label;
        }
        label.Text = tab.Title;
        item.SetValue(AutomationProperties.NameProperty, tab.Title);
        if (tab.Status == TabState.Disabled) label.SetResourceReference(TextBlock.ForegroundProperty, "MaMuted");
        else label.ClearValue(TextBlock.ForegroundProperty);
        Blink(label, TabStrip.Blinks(tab), tab.Id);
    }

    /// <summary>Dims the label for a flash once a second at the tab's own phase while it blinks; stops it otherwise.</summary>
    private static void Blink(TextBlock label, bool on, string key)
    {
        var blinking = label.Tag is true;
        if (on == blinking) return;
        label.Tag = on;
        if (!on)
        {
            label.BeginAnimation(OpacityProperty, null);
            return;
        }
        var period = TabStrip.BlinkPeriod;
        var flash = new DoubleAnimationUsingKeyFrames
        {
            Duration = period,
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = -TimeSpan.FromMilliseconds(Math.Round(TabStrip.BlinkPhase(key) * period.TotalMilliseconds)),
        };
        flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.35, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TabStrip.BlinkFlash)));
        flash.Freeze();
        label.BeginAnimation(OpacityProperty, flash);
    }

    /// <summary>Selects the routed CLI's tab, or none on a login's page, and scrolls it into view.</summary>
    private void Select()
    {
        var item = _tabId is not null && _items.TryGetValue(_tabId, out var found) ? found : null;
        if (item is null) Strip.SelectedIndex = -1;
        else if (!ReferenceEquals(Strip.SelectedItem, item)) Strip.SelectedItem = item;
        item?.BringIntoView();
    }

    private void UpdateWaiting()
    {
        var waiting = _waiting.Value;
        var any = Entry is not null && waiting is { Keys.Count: > 0 };
        NextWaiting.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;
        NextWaiting.Content = waiting!.Text;
        NextWaiting.ToolTip = waiting.ToolTip;
        NextWaiting.SetValue(AutomationProperties.NameProperty, waiting.Text);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Strip) || _updating) return;
        // The strip selects a tab by itself when it fills; only a pick of the user's opens a CLI, anything else is put back.
        var picked = Strip.IsKeyboardFocusWithin || Strip.IsMouseOver;
        if (picked && Strip.SelectedItem is MaTabItem { DataContext: string tabId })
        {
            Go(tabId);
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            _updating = true;
            try
            {
                Select();
            }
            finally
            {
                _updating = false;
            }
        });
    }

    /// <summary>A right click selects the tab under it, as a left click does.</summary>
    private void OnRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is MaTabItem { DataContext: string tabId }) Go(tabId);
    }

    private void OnReordered(object? sender, TabReorderEventArgs e)
    {
        if (e.MovedItem is not string moved || Entry is null) return;
        var plan = TabStrip.Reorder([.. Entry.Tabs.Select(tab => tab.Id)], moved, e.NewIndex);
        if (plan is null) return;
        var client = _app.Host.Client;
        _ = Task.Run(async () =>
        {
            bool done;
            try
            {
                done = await client.CallAsync<bool>(OrchestratorMethodNames.CmdTabsReorder, plan).ConfigureAwait(false);
            }
            catch (Exception)
            {
                done = false;
            }
            if (done) return;
            await Dispatcher.InvokeAsync(() => MaMessageBox.Show(Window.GetWindow(this) ?? Application.Current.MainWindow,
                "Couldn't reorder the CLI.", "Reorder", MessageBoxButton.OK, MessageBoxImage.Warning));
        });
    }

    private void OnNextWaiting(object sender, RoutedEventArgs e)
    {
        if (TabStrip.NextWaiting(_waiting.Value?.Keys ?? [], _app.Navigator.Shown) is { } route) _app.Navigator.Navigate(route);
    }

    private void Go(string tabId)
    {
        OrchestratorRoute route = new OrchestratorRoute.Cli(tabId);
        if (!Equals(route, _app.Navigator.Shown)) _app.Navigator.Navigate(route);
    }
}
