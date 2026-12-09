using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Code.Sidebar;

/// <summary>
/// The left tree (M.ORCH-T4373), as Electron's SidebarTree.tsx: machines > logins > CLIs from the sidebar slice in the kit's
/// MaTree, each row its name and a status light, the last child of a login on the "L" elbow. The rows are worked out on a
/// pool thread (<see cref="SidebarNodes.Of"/>) and only laid over the nodes here. A machine's or a login's expansion is the
/// mesh's (M.ORCH-T4466): it follows the slice, and opening or closing one sends cmd.sidebar.setExpanded. Picking a CLI goes
/// to its route, another machine's after cmd.mesh.openPeerTab opened it here; a login's row goes to the login's route and
/// its arrow opens and closes it. The selection follows the routed CLI. It shows in the Code area only.
/// </summary>
public partial class SidebarTree : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<MaTreeNode> _roots = [];
    private readonly SliceViewModel<SidebarSlice> _slice;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MaTreeNode, MaTreeNode> _watched = new();
    private bool _following;

    public SidebarTree()
    {
        InitializeComponent();
        Tree.ItemsSource = _roots;
        _slice = new SliceViewModel<SidebarSlice>(_app.Host.Client, OrchestratorStatePaths.Sidebar, Dispatcher);
        _slice.PropertyChanged += (_, _) => Project(_slice.Value);
        Loaded += (_, _) =>
        {
            _app.Navigator.Changed -= OnRouteChanged;
            _app.Navigator.Changed += OnRouteChanged;
            OnRouteChanged();
            if (Window.GetWindow(this) is { } window) window.Closed += (_, _) => _slice.Dispose();
        };
        Unloaded += (_, _) => _app.Navigator.Changed -= OnRouteChanged;
    }

    private void Project(SidebarSlice? slice) =>
        Task.Run(() =>
        {
            var items = SidebarNodes.Of(slice);
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(slice, _slice.Value)) return;
                Lay(_roots, items);
                Follow(_roots);
                Empty.Text = slice is null ? "Connecting to the backend..." : "No machines";
                Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                SelectRouted();
            });
        });

    /// <summary>Makes <paramref name="nodes"/> the rows of <paramref name="items"/>, keeping each node a key still names (and so its expansion).</summary>
    private static void Lay(ObservableCollection<MaTreeNode> nodes, IReadOnlyList<SidebarItem> items)
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var at = index;
            while (at < nodes.Count && nodes[at].Key != item.Key) at++;
            var old = at < nodes.Count ? nodes[at] : null;
            MaTreeNode node;
            // A node's name is fixed (it is the row's automation name), so a renamed row is a new node in the old one's place.
            if (old is not null && old.Name == item.Label)
            {
                node = old;
                if (at != index) nodes.Move(at, index);
                ((SidebarRow)node.Tag!).Item = item;
            }
            else
            {
                var row = new SidebarRow(item) { IsSelected = old?.Tag is SidebarRow { IsSelected: true } };
                node = new MaTreeNode(item.Label, item.Key, item.Kind == SidebarRowKind.Cli, row) { IsExpanded = old?.IsExpanded ?? item.Expanded };
                if (old is not null) nodes.RemoveAt(at);
                nodes.Insert(index, node);
            }
            Lay(node.Children, item.Children);
        }
        while (nodes.Count > items.Count) nodes.RemoveAt(nodes.Count - 1);
    }

    /// <summary>Opens or closes each machine and login as the slice says, and watches each for the person's own toggle.</summary>
    private void Follow(IEnumerable<MaTreeNode> nodes)
    {
        _following = true;
        try
        {
            foreach (var node in nodes)
            {
                if (node.Tag is not SidebarRow { Item.Kind: SidebarRowKind.Machine or SidebarRowKind.Login } row) continue;
                if (!_watched.TryGetValue(node, out _))
                {
                    _watched.Add(node, node);
                    node.PropertyChanged += OnNodeChanged;
                }
                node.IsExpanded = row.Item.Expanded;
                Follow(node.Children);
            }
        }
        finally
        {
            _following = false;
        }
    }

    /// <summary>A toggle the slice did not make goes to every node as cmd.sidebar.setExpanded; a failed call closes or opens it back.</summary>
    private void OnNodeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_following || e.PropertyName != nameof(MaTreeNode.IsExpanded) || sender is not MaTreeNode { Tag: SidebarRow row } node) return;
        if (SidebarState.ChangeOf(row.Item, node.IsExpanded) is not { } change) return;
        Task.Run(async () =>
        {
            try
            {
                await _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdSidebarSetExpanded, change).ConfigureAwait(false);
            }
            catch (HostCallException)
            {
                _ = Dispatcher.BeginInvoke(() => Follow([node]));
            }
        });
    }

    private void OnRouteChanged()
    {
        Visibility = _app.Navigator.Area == OrchestratorArea.Code ? Visibility.Visible : Visibility.Collapsed;
        SelectRouted();
    }

    /// <summary>Marks the routed CLI's row, the first with its tab id, and no other.</summary>
    private void SelectRouted()
    {
        var tabId = (_app.Navigator.Shown as OrchestratorRoute.Cli)?.TabId;
        var found = false;
        foreach (var row in Rows(_roots))
        {
            var routed = !found && tabId is not null && row.Item.Cli?.TabId == tabId;
            found |= routed;
            row.IsSelected = routed;
        }
    }

    private static IEnumerable<SidebarRow> Rows(IEnumerable<MaTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Tag is SidebarRow row) yield return row;
            foreach (var child in Rows(node.Children)) yield return child;
        }
    }

    private void OnLeafSelected(object sender, RoutedPropertyChangedEventArgs<MaTreeNode?> e)
    {
        if (e.NewValue?.Tag is not SidebarRow { Item: { Cli: { } cli, Machine: var machine } }) return;
        if (machine.IsThis) Go(new OrchestratorRoute.Cli(cli.TabId));
        else _ = OpenPeerAsync(machine, cli);
    }

    private async Task OpenPeerAsync(SidebarMachine machine, SidebarCli cli)
    {
        try
        {
            var opened = await _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdMeshOpenPeerTab, SidebarNodes.PeerCliParams(machine, cli));
            if (opened) Go(new OrchestratorRoute.Cli(SidebarNodes.PeerTabId(machine, cli)));
        }
        catch (HostCallException)
        {
        }
        SelectRouted();
    }

    /// <summary>A login's row goes to the login; its arrow is left to the kit, which opens and closes it.</summary>
    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement source || source.Name == MaTreeItem.PartArrow) return;
        DependencyObject? item = source;
        while (item is not null and not MaTreeItem) item = VisualTreeHelper.GetParent(item);
        if (item is not MaTreeItem { DataContext: MaTreeNode { Tag: SidebarRow { Item: { Kind: SidebarRowKind.Login, Login: { } login } } } } row) return;
        row.Focus();
        Go(new OrchestratorRoute.Login(login.Email));
        e.Handled = true;
    }

    /// <summary>Goes to the route unless its page already shows, so a selection that only follows the route moves nothing.</summary>
    private void Go(OrchestratorRoute route)
    {
        if (!Equals(route, _app.Navigator.Shown)) _app.Navigator.Navigate(route);
    }
}
