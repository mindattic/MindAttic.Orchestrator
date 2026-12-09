using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MindAttic.Orchestrator.Client.Routing;

namespace MindAttic.Orchestrator.WpfShell.Shell;

/// <summary>
/// The Code, Tickets and Flow tabs (M.ORCH-T4372). The selected tab is the area of the page the <see cref="Navigator"/>
/// shows; choosing one, or Ctrl+1, 2 or 3 anywhere in the window, goes to that area as it was last shown.
/// </summary>
public partial class AreaTabs : UserControl
{
    private readonly Navigator _navigator = ((App)Application.Current).Navigator;
    private readonly List<KeyBinding> _keys = [];
    private Window? _window;

    public AreaTabs()
    {
        InitializeComponent();
        CodeTab.Tag = OrchestratorArea.Code;
        TicketsTab.Tag = OrchestratorArea.Tickets;
        FlowTab.Tag = OrchestratorArea.Flow;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        OnUnloaded(sender, e);
        _navigator.Changed += Select;
        Select();
        _window = Window.GetWindow(this);
        if (_window is null) return;
        Key[] keys = [Key.D1, Key.D2, Key.D3];
        foreach (var (key, area) in keys.Zip(Enum.GetValues<OrchestratorArea>()))
        {
            var binding = new KeyBinding(new GoToArea(_navigator, area), key, ModifierKeys.Control);
            _keys.Add(binding);
            _window.InputBindings.Add(binding);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _navigator.Changed -= Select;
        foreach (var binding in _keys) _window?.InputBindings.Remove(binding);
        _keys.Clear();
        _window = null;
    }

    private void Select()
    {
        foreach (TabItem tab in Tabs.Items)
            if ((OrchestratorArea)tab.Tag == _navigator.Area) Tabs.SelectedItem = tab;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Before it is loaded the strip selects its first tab by itself, which is no choice of the user's.
        if (!IsLoaded || !ReferenceEquals(e.OriginalSource, Tabs) || Tabs.SelectedItem is not TabItem { Tag: OrchestratorArea area }) return;
        _navigator.GoToArea(area);
    }

    private sealed class GoToArea(Navigator navigator, OrchestratorArea area) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => navigator.GoToArea(area);
    }
}
