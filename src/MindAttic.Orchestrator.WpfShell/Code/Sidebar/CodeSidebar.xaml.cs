using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>
/// The Code area's sidebar (M.ORCH-T4466), as Electron's CodeSidebar.tsx: its panels in the kit's MaPanelGroup, their order
/// and the collapsed ones kept on this machine (<see cref="SidebarPanels"/>), and its width the layout slice's, every mesh
/// node's; dragging its edge sends cmd.layout.sidebarWidth. It shows in the Code area only.
/// </summary>
public partial class CodeSidebar : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly SliceViewModel<LayoutSlice> _layout;
    private bool _dragging;

    public CodeSidebar()
    {
        InitializeComponent();
        Column.Width = new GridLength(SidebarState.DefaultWidth);
        _layout = new SliceViewModel<LayoutSlice>(_app.Host.Client, OrchestratorStatePaths.Layout, Dispatcher);
        _layout.PropertyChanged += (_, _) => FollowWidth();
        Edge.DragStarted += (_, _) => _dragging = true;
        Edge.DragDelta += OnDragDelta;
        Edge.DragCompleted += OnDragCompleted;
        Panels.OrderChanged += (_, _) => KeepPanels();
        foreach (var panel in Panels.Items.OfType<MaPanel>())
        {
            panel.Expanded += (_, _) => KeepPanels();
            panel.Collapsed += (_, _) => KeepPanels();
        }
        Task.Run(() =>
        {
            var kept = SidebarPanels.Read();
            Dispatcher.BeginInvoke(() => ApplyPanels(kept));
        });
        Loaded += (_, _) =>
        {
            _app.Navigator.Changed -= OnRouteChanged;
            _app.Navigator.Changed += OnRouteChanged;
            OnRouteChanged();
            if (Window.GetWindow(this) is { } window) window.Closed += (_, _) => _layout.Dispose();
        };
        Unloaded += (_, _) => _app.Navigator.Changed -= OnRouteChanged;
    }

    private void OnRouteChanged() =>
        Visibility = _app.Navigator.Area == OrchestratorArea.Code ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Takes the layout slice's width, unless the edge is being dragged.</summary>
    private void FollowWidth()
    {
        if (!_dragging) Column.Width = new GridLength(SidebarState.WidthOf(_layout.Value));
    }

    private void OnDragDelta(object sender, DragDeltaEventArgs e) =>
        Column.Width = new GridLength(Math.Clamp(Column.ActualWidth + e.HorizontalChange, SidebarState.MinWidth, SidebarState.MaxWidth));

    /// <summary>Sends the dragged width to every node; a refused or failed call goes back to the slice's.</summary>
    private void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragging = false;
        var width = (long)Math.Round(Column.Width.Value);
        if (width == (long)SidebarState.WidthOf(_layout.Value)) return;
        Task.Run(async () =>
        {
            try
            {
                await _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdLayoutSidebarWidth, new CmdLayoutSidebarWidthParams(width))
                    .ConfigureAwait(false);
            }
            catch (HostCallException)
            {
                _ = Dispatcher.BeginInvoke(FollowWidth);
            }
        });
    }

    private void ApplyPanels(SidebarPanels kept)
    {
        if (kept.Order.Count > 0) Panels.ApplyOrder(kept.Order);
        foreach (var panel in Panels.Items.OfType<MaPanel>())
            if (MaPanelGroup.GetPanelKey(panel) is { } key && kept.Collapsed.Contains(key)) panel.IsExpanded = false;
    }

    private void KeepPanels()
    {
        var panels = Panels.Items.OfType<MaPanel>().ToList();
        var kept = new SidebarPanels(
            [.. panels.Select(MaPanelGroup.GetPanelKey).OfType<string>()],
            [.. panels.Where(panel => !panel.IsExpanded).Select(MaPanelGroup.GetPanelKey).OfType<string>()]);
        Task.Run(kept.Keep);
    }
}
