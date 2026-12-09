using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MindAttic.Components.Wpf.Controls;
using MindAttic.Orchestrator.Client;
using MindAttic.Orchestrator.Client.Routing;
using MindAttic.Orchestrator.Ui.Contract;
using MindAttic.Orchestrator.WpfShell.Shell;
using MindAttic.Orchestrator.WpfShell.Slices;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>
/// The Tickets area (M.ORCH-T4521), as Electron's TicketsArea.tsx and TicketTree.tsx: the filters over the ticketTree
/// slice's repos > epics > features > stories > tasks in the kit's MaTree. The rows are worked out on a pool thread
/// (<see cref="TicketNodes.Of"/>) and only laid over the nodes here. Expansion is the global login's in Core: a node shows
/// open as the slice says, and opening or closing one sends cmd.tickets.expand or cmd.tickets.collapse, so its children
/// load when it opens; until the slice says so the node keeps what was asked. tickets/{id} selects that ticket, scrolls it
/// into view and expands its repo and ancestors to reveal it; one the slice doesn't hold yet is revealed through
/// cmd.tickets.reveal, which expands its path in Core so the slice loads it (M.ORCH-T4522). A leaf picked in the tree, or a
/// ticket id typed whole in Find and Enter, opens its route; a worked leaf shows who works it (the sidebar and logins slices).
/// </summary>
public partial class TicketsArea : UserControl, IDisposable
{
    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<MaTreeNode> _roots = [];
    private readonly SliceViewModel<TicketTreeSlice> _slice;
    private readonly SliceViewModel<SidebarSlice> _sidebar;
    private readonly SliceViewModel<LoginsSlice> _logins;
    private readonly Dictionary<string, bool> _asked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _revealAsked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _found = new(StringComparer.Ordinal);
    private TicketFilter _filter = TicketFilter.None;
    private string? _id;
    private string? _scrolledTo;
    private bool _laying;

    public TicketsArea()
    {
        InitializeComponent();
        Tree.ItemsSource = _roots;
        Filters.Changed += filter =>
        {
            _filter = filter;
            Project();
        };
        Filters.Found += OnFind;
        _slice = new SliceViewModel<TicketTreeSlice>(_app.Host.Client, OrchestratorStatePaths.TicketTree, Dispatcher);
        _slice.PropertyChanged += (_, _) =>
        {
            Reveal();
            Project();
        };
        _sidebar = new SliceViewModel<SidebarSlice>(_app.Host.Client, OrchestratorStatePaths.Sidebar, Dispatcher);
        _sidebar.PropertyChanged += (_, _) => Project();
        _logins = new SliceViewModel<LoginsSlice>(_app.Host.Client, OrchestratorStatePaths.Logins, Dispatcher);
        _logins.PropertyChanged += (_, _) => Project();
    }

    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        IsDisposed = true;
        _slice.Dispose();
        _sidebar.Dispose();
        _logins.Dispose();
    }

    /// <summary>Shows the route's ticket (null for none): selected, in view and revealed.</summary>
    public void Show(string? id)
    {
        if (string.Equals(id, _id, StringComparison.OrdinalIgnoreCase)) return;
        _id = id;
        _scrolledTo = null;
        Reveal();
        Project();
    }

    /// <summary>Expands the routed ticket's repo and ancestors, or asks Core to reveal one the slice doesn't hold yet.</summary>
    private void Reveal()
    {
        var slice = _slice.Value;
        if (_id is not { } id || slice is null) return;
        var path = TicketNodes.RevealPath(slice, id);
        if (path is null)
        {
            if (!_revealAsked.Add($"reveal:{id.ToUpperInvariant()}")) return;
            _ = RevealAsync(id);
            return;
        }
        var open = TicketNodes.ExpandedKeys(slice);
        for (var index = 0; index < path.Count; index++)
        {
            var key = index == 0 ? TicketNodes.RepoKey(path[index]) : TicketNodes.TicketKey(path[index]);
            if (open.Contains(key) || !_revealAsked.Add(key)) continue;
            _ = SendAsync(key, true, remember: false);
        }
    }

    private async Task RevealAsync(string id)
    {
        try
        {
            var answer = await Task.Run(() => _app.Host.Client.CallAsync<TicketReveal?>(OrchestratorMethodNames.CmdTicketsReveal, new CmdTicketsRevealParams(id)));
            _found[id.ToUpperInvariant()] = answer?.Repo;
            Project();
        }
        catch (HostCallException)
        {
            // Left as "Finding": Electron says nothing more when the call fails.
        }
    }

    private void OnFind(string text)
    {
        if (OrchestratorRoute.Parse($"/tickets/{text.Trim()}") is OrchestratorRoute.Tickets { Id: { Length: > 0 } } route)
            _app.Navigator.Navigate(route);
    }

    private void OnLeafSelected(object sender, RoutedPropertyChangedEventArgs<MaTreeNode?> e)
    {
        if (e.NewValue is { Tag: TicketNode { Item: { IsTicket: true, Id: { } id } } })
            _app.Navigator.Navigate(new OrchestratorRoute.Tickets(id));
    }

    private void Project()
    {
        var slice = _slice.Value;
        var sidebar = _sidebar.Value;
        var logins = _logins.Value;
        var filter = _filter;
        var id = _id;
        Task.Run(() =>
        {
            var items = TicketNodes.Of(slice, filter, sidebar, logins);
            var selected = id is null ? null : TicketNodes.TicketKeyOf(slice, id);
            var repos = slice is null ? [] : slice.Repos.Select(repo => repo.Repo).ToList();
            var statuses = TicketNodes.Statuses(slice);
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(slice, _slice.Value) || !ReferenceEquals(filter, _filter) || id != _id) return;
                Filters.SetChoices(repos, statuses);
                _laying = true;
                try { Lay(_roots, items); }
                finally { _laying = false; }
                Empty.Text = slice is null ? "Connecting to the backend..." : "No tickets";
                Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                Note.Text = id is not null && slice is not null && selected is null ? TicketNodes.RevealNote(id, _found) : "";
                Note.Visibility = Note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                Select(selected);
            });
        });
    }

    /// <summary>Marks the routed ticket's row and, the first time it is laid, scrolls it into view.</summary>
    private void Select(string? key)
    {
        var path = key is null ? null : PathTo(_roots, key);
        Mark(_roots, path?[^1]);
        if (path is null || _scrolledTo == key) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            ItemsControl parent = Tree;
            MaTreeItem? container = null;
            foreach (var node in path)
            {
                parent.UpdateLayout();
                container = parent.ItemContainerGenerator.ContainerFromItem(node) as MaTreeItem;
                if (container is null) return;
                parent = container;
            }
            if (container?.Template.FindName("Bd", container) is not FrameworkElement row) return;
            row.BringIntoView();
            _scrolledTo = key;
        });
    }

    private static List<MaTreeNode>? PathTo(IEnumerable<MaTreeNode> nodes, string key)
    {
        foreach (var node in nodes)
        {
            if (node.Key == key) return [node];
            if (PathTo(node.Children, key) is { } below)
            {
                below.Insert(0, node);
                return below;
            }
        }
        return null;
    }

    private static void Mark(IEnumerable<MaTreeNode> nodes, MaTreeNode? selected)
    {
        foreach (var node in nodes)
        {
            if (node.Tag is TicketNode ticket) ticket.Selected = ReferenceEquals(node, selected);
            Mark(node.Children, selected);
        }
    }

    /// <summary>Makes <paramref name="nodes"/> the rows of <paramref name="items"/>, keeping each node a key still names.</summary>
    private void Lay(ObservableCollection<MaTreeNode> nodes, IReadOnlyList<TicketItem> items)
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var at = index;
            while (at < nodes.Count && nodes[at].Key != item.Key) at++;
            var old = at < nodes.Count ? nodes[at] : null;
            MaTreeNode node;
            // A node's name is fixed (it is the row's automation name), so a renamed row is a new node in the old one's place.
            if (old is not null && old.Name == item.Label && old.IsLeaf == !item.Group)
            {
                node = old;
                if (at != index) nodes.Move(at, index);
                ((TicketNode)node.Tag!).Item = item;
            }
            else
            {
                node = new MaTreeNode(item.Label, item.Key, !item.Group, new TicketNode(item));
                node.PropertyChanged += OnNodeChanged;
                if (old is not null) nodes.RemoveAt(at);
                nodes.Insert(index, node);
            }
            node.IsExpanded = ExpandedOf(item);
            Lay(node.Children, item.Children);
        }
        while (nodes.Count > items.Count) nodes.RemoveAt(nodes.Count - 1);
    }

    /// <summary>Open as the slice says, or as asked while the slice doesn't say so yet.</summary>
    private bool ExpandedOf(TicketItem item)
    {
        if (!item.Group || !_asked.TryGetValue(item.Key, out var asked)) return item.Group && item.Expanded;
        if (asked == item.Expanded) _asked.Remove(item.Key);
        return asked;
    }

    private void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_laying || e.PropertyName != nameof(MaTreeNode.IsExpanded) || sender is not MaTreeNode { IsLeaf: false } node) return;
        var open = node.IsExpanded;
        _asked[node.Key] = open;
        _ = SendAsync(node.Key, open);
    }

    private async Task SendAsync(string key, bool open, bool remember = true)
    {
        var id = TicketNodes.IdOfKey(key);
        try
        {
            if (open) await Task.Run(() => _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdTicketsExpand, new CmdTicketsExpandParams(id)));
            else await Task.Run(() => _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdTicketsCollapse, new CmdTicketsCollapseParams(id)));
        }
        catch (HostCallException)
        {
            if (!remember) return;
            if (_asked.TryGetValue(key, out var asked) && asked == open) _asked.Remove(key);
            Project();
        }
    }
}

/// <summary>The Tickets area's page (M.ORCH-T4521): one for tickets and every tickets/{id}, made again once it was left.</summary>
public sealed class TicketsModule : IShellModule
{
    private TicketsArea? _page;

    public void Register(ShellRegistry registry) =>
        registry.Page<OrchestratorRoute.Tickets>(route =>
        {
            if (_page is null || _page.IsDisposed) _page = new TicketsArea();
            _page.Show(route.Id);
            return _page;
        });
}
