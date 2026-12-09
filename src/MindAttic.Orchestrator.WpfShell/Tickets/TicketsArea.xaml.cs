using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
/// load when it opens; until the slice says so the node keeps what was asked. The ticket route's reveal and selection,
/// the working badge and the map are not built here.
/// </summary>
public partial class TicketsArea : UserControl, IDisposable
{
    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<MaTreeNode> _roots = [];
    private readonly SliceViewModel<TicketTreeSlice> _slice;
    private readonly Dictionary<string, bool> _asked = new(StringComparer.Ordinal);
    private TicketFilter _filter = TicketFilter.None;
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
        _slice = new SliceViewModel<TicketTreeSlice>(_app.Host.Client, OrchestratorStatePaths.TicketTree, Dispatcher);
        _slice.PropertyChanged += (_, _) => Project();
    }

    public void Dispose() => _slice.Dispose();

    private void Project()
    {
        var slice = _slice.Value;
        var filter = _filter;
        Task.Run(() =>
        {
            var items = TicketNodes.Of(slice, filter);
            var repos = slice is null ? [] : slice.Repos.Select(repo => repo.Repo).ToList();
            var statuses = TicketNodes.Statuses(slice);
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(slice, _slice.Value) || !ReferenceEquals(filter, _filter)) return;
                Filters.SetChoices(repos, statuses);
                _laying = true;
                try { Lay(_roots, items); }
                finally { _laying = false; }
                Empty.Text = slice is null ? "Connecting to the backend..." : "No tickets";
                Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        });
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

    private async Task SendAsync(string key, bool open)
    {
        var id = TicketNodes.IdOfKey(key);
        try
        {
            if (open) await Task.Run(() => _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdTicketsExpand, new CmdTicketsExpandParams(id)));
            else await Task.Run(() => _app.Host.Client.CallAsync<bool>(OrchestratorMethodNames.CmdTicketsCollapse, new CmdTicketsCollapseParams(id)));
        }
        catch (HostCallException)
        {
            if (_asked.TryGetValue(key, out var asked) && asked == open) _asked.Remove(key);
            Project();
        }
    }
}

/// <summary>The Tickets area's page (M.ORCH-T4521): tickets and tickets/{id}.</summary>
public sealed class TicketsModule : IShellModule
{
    public void Register(ShellRegistry registry) => registry.Page<OrchestratorRoute.Tickets>(_ => new TicketsArea());
}
