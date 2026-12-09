using MindAttic.Components.Wpf.Mvvm;
using MindAttic.Orchestrator.Ui.Contract;

namespace MindAttic.Orchestrator.WpfShell.Tickets;

/// <summary>The tree's filters, as Electron's TicketFilter: a null (or empty) one is off.</summary>
public sealed record TicketFilter(string? Repo, string? Status, string? Level, bool ApprovedOnly, string Find)
{
    public static readonly TicketFilter None = new(null, null, null, false, "");

    public bool Filtering => Status is not null || Level is not null || ApprovedOnly || Find.Trim().Length > 0;
}

public enum TicketRowKind
{
    Repo,
    Ticket,
}

/// <summary>A leaf's state badge, as Electron's leafBadges: being worked, blocked by an open prerequisite, or ready.</summary>
public enum TicketLeafState
{
    None,
    Working,
    Blocked,
    Ready,
}

/// <summary>What one row of the ticket tree shows (M.ORCH-T4521), worked out from the ticketTree slice off the UI thread.</summary>
public sealed record TicketItem(
    string Key,
    TicketRowKind Kind,
    string Label,
    string Title,
    string? Id,
    string? Level,
    string Status,
    string? Meta,
    bool Group,
    bool Expanded,
    long Done,
    long Of,
    TicketLeafState State,
    string? StateTip,
    WorkingView? Working,
    IReadOnlyList<TicketItem> Children)
{
    public bool IsRepo => Kind == TicketRowKind.Repo;

    public bool IsTicket => Kind == TicketRowKind.Ticket;

    public bool Closed => IsTicket && Status != "open";

    /// <summary>The level's letter, as Electron's levelGlyphs; "?" for a ticket with no level.</summary>
    public string LevelGlyph => Level switch { "epic" => "E", "feature" => "F", "story" => "S", "task" => "T", _ => "?" };

    public string LevelName => Level is { Length: > 0 } ? Level : "no level";

    /// <summary>A repo and a container show their progress; a leaf shows its state instead.</summary>
    public bool ShowsProgress => IsRepo || Group;

    public bool ProgressDone => Of > 0 && Done >= Of;

    public long ProgressMax => Math.Max(Of, 1);

    public string ProgressTip => $"{Done} of {Of} tasks done";

    public string ProgressName => $"{Id ?? Title} progress";

    public bool ShowsState => !ShowsProgress && State != TicketLeafState.None && !ShowsWorking;

    /// <summary>A worked leaf shows who works it instead of its state word.</summary>
    public bool ShowsWorking => !ShowsProgress && State == TicketLeafState.Working && Working is not null;

    public string StateWord => State switch
    {
        TicketLeafState.Working => "working",
        TicketLeafState.Blocked => "blocked",
        TicketLeafState.Ready => "ready",
        _ => "",
    };
}

/// <summary>A tree node's <c>Tag</c>: the row's <see cref="TicketItem"/>, replaced as the slice changes.</summary>
public sealed class TicketNode(TicketItem item) : ObservableObject
{
    private TicketItem _item = item;
    private bool _selected;

    /// <summary>The ticket the route names (a group as well as a leaf, which the kit's tree never selects).</summary>
    public bool Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public TicketItem Item
    {
        get => _item;
        set => Set(ref _item, value);
    }
}

/// <summary>
/// The ticketTree slice as rows (M.ORCH-T4521), as Electron's ticketNodes.ts: each repo, its roots and, under each
/// expandable ticket, its loaded children in the slice's tree order (one not loaded yet is an empty group, so its arrow
/// shows). With a filter on, a ticket shows when it or a loaded descendant passes; a repo shows unless the repo filter
/// leaves it out. Expansion is the global login's in Core.
/// </summary>
public static class TicketNodes
{
    /// <summary>The expansion this window shows and sends: the global login's (cmd.tickets.expand with no login).</summary>
    public const string GlobalLogin = "";

    public static readonly IReadOnlyList<string> Levels = ["epic", "feature", "story", "task"];

    public static string RepoKey(string repo) => $"r|{repo}";

    public static string TicketKey(string id) => $"t|{id}";

    /// <summary>The repo name or ticket id a node key stands for, as cmd.tickets.expand takes it.</summary>
    public static string IdOfKey(string key) => key[2..];

    /// <summary>Whether <paramref name="node"/> passes the filters by itself (the repo filter applies to its repo row).</summary>
    public static bool Matches(TicketTreeNode node, TicketFilter filter)
    {
        if (filter.Status is not null && node.Status != filter.Status) return false;
        if (filter.Level is not null && node.Level != filter.Level) return false;
        if (filter.ApprovedOnly && node.Approval != "approved") return false;
        var find = filter.Find.Trim();
        return find.Length == 0
            || node.Id.Contains(find, StringComparison.OrdinalIgnoreCase)
            || node.Title.Contains(find, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The node keys of what the global login has expanded.</summary>
    public static HashSet<string> ExpandedKeys(TicketTreeSlice? slice)
    {
        if (slice is null || !slice.Expanded.TryGetValue(GlobalLogin, out var ids)) return [];
        var repos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in slice.Repos) repos.TryAdd(repo.Repo, repo.Repo);
        var tickets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in slice.Nodes) tickets.TryAdd(node.Id, node.Id);
        return [.. ids.Select(id => repos.TryGetValue(id, out var repo) ? RepoKey(repo) : TicketKey(tickets.GetValueOrDefault(id, id)))];
    }

    /// <summary>The statuses the loaded tickets have, sorted, for the status filter.</summary>
    public static IReadOnlyList<string> Statuses(TicketTreeSlice? slice) =>
        slice is null ? [] : [.. slice.Nodes.Select(node => node.Status).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>A leaf's state: being worked, blocked by an open prerequisite, or ready (open and approved); none otherwise.</summary>
    public static TicketLeafState StateOf(TicketTreeNode node) => node switch
    {
        { Working: not null } => TicketLeafState.Working,
        { Status: not "open" } => TicketLeafState.None,
        { Blocked: true } => TicketLeafState.Blocked,
        { Approval: "approved" } => TicketLeafState.Ready,
        _ => TicketLeafState.None,
    };

    /// <summary>
    /// What to expand to reveal ticket <paramref name="id"/>: its repo, then its ancestors from the top, or null when the
    /// ticket isn't in the slice (nothing loaded names it yet).
    /// </summary>
    public static IReadOnlyList<string>? RevealPath(TicketTreeSlice? slice, string id)
    {
        if (slice is null) return null;
        var byId = new Dictionary<string, TicketTreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var each in slice.Nodes) byId.TryAdd(each.Id, each);
        if (!byId.TryGetValue(id, out var node)) return null;
        var path = new List<string>();
        for (var parent = node.ParentId; parent is not null; parent = byId.GetValueOrDefault(parent)?.ParentId) path.Insert(0, parent);
        path.Insert(0, node.Repo);
        return path;
    }

    /// <summary>The key of ticket <paramref name="id"/> as the slice spells it, when it is there.</summary>
    public static string? TicketKeyOf(TicketTreeSlice? slice, string id) =>
        slice?.Nodes.FirstOrDefault(node => string.Equals(node.Id, id, StringComparison.OrdinalIgnoreCase)) is { } found
            ? TicketKey(found.Id)
            : null;

    /// <summary>
    /// What tickets/{id} says while the tree doesn't show <paramref name="id"/>, by what cmd.tickets.reveal answered
    /// (<paramref name="found"/>, by upper-case id: its repo, or null for no such ticket; absent while it's asked).
    /// </summary>
    public static string RevealNote(string id, IReadOnlyDictionary<string, string?> found)
    {
        if (!found.TryGetValue(id.ToUpperInvariant(), out var repo)) return $"Finding {id} in the tree…";
        if (repo is null) return $"There's no ticket {id}.";
        return $"{id} is in {repo}, under a finished branch the tree leaves out.";
    }

    /// <summary>The tree's rows: none before the slice arrives. A worked leaf's badge reads the sidebar and logins slices.</summary>
    public static IReadOnlyList<TicketItem> Of(TicketTreeSlice? slice, TicketFilter filter, SidebarSlice? sidebar = null, LoginsSlice? logins = null)
    {
        if (slice is null) return [];
        var children = new Dictionary<string, List<TicketTreeNode>>(StringComparer.Ordinal);
        foreach (var node in slice.Nodes)
        {
            var parent = node.ParentId is null ? RepoKey(node.Repo) : TicketKey(node.ParentId);
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = [];
            list.Add(node);
        }
        var expanded = ExpandedKeys(slice);
        var on = filter.Filtering;

        TicketItem? Build(TicketTreeNode node)
        {
            var key = TicketKey(node.Id);
            var kids = Kids(key);
            if (on && kids.Count == 0 && !Matches(node, filter)) return null;
            var group = node.Expandable || node.ChildCount > 0;
            var state = group ? TicketLeafState.None : StateOf(node);
            var tip = state switch
            {
                TicketLeafState.Blocked => $"Blocked by {string.Join(", ", node.BlockedBy)}",
                TicketLeafState.Ready => "Open, approved and unblocked",
                _ => null,
            };
            return new(key, TicketRowKind.Ticket, $"{node.Id} {node.Title}", node.Title, node.Id, node.Level, node.Status, null,
                group, expanded.Contains(key), node.LeavesDone, node.Leaves, state, tip,
                state == TicketLeafState.Working && node.Working is { } worker ? Working.ViewOf(worker, sidebar, logins) : null, kids);
        }

        List<TicketItem> Kids(string key) =>
            children.TryGetValue(key, out var list) ? [.. list.Select(Build).OfType<TicketItem>()] : [];

        return [.. slice.Repos
            .Where(repo => filter.Repo is null || repo.Repo == filter.Repo)
            .Select(repo =>
            {
                var key = RepoKey(repo.Repo);
                return new TicketItem(key, TicketRowKind.Repo, repo.Repo, repo.Repo, null, null, "", $"{repo.Open} open",
                    true, expanded.Contains(key), repo.LeavesDone, repo.Leaves, TicketLeafState.None, null, null, Kids(key));
            })];
    }
}
