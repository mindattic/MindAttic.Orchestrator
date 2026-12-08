using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tickets;

/// <summary>Who works a ticket now (M.ORCH-T3872): its login, its Claude session and the mesh node that session runs on, each
/// null when unknown.</summary>
public sealed record TicketWorker(string? Login, string? Session, string? Node);

/// <summary>One ticket in the tree (M.ORCH-T3872): its place (<see cref="ParentId"/>, null for a repo's root), what it is, whether a
/// ticket it requires is still open (<see cref="Blocked"/>, those in <see cref="BlockedBy"/>), the leaves under it and how many are
/// done (a leaf is itself), and who works it. <see cref="Expandable"/> is whether it has children.</summary>
public sealed record TicketTreeNode(string Id, string Repo, string? ParentId, string Title, string? Level, string Status, string Approval,
    long Priority, long? Estimate, bool Blocked, IReadOnlyList<string> BlockedBy, int Leaves, int LeavesDone, double Progress,
    int ChildCount, bool Expandable, TicketWorker? Working);

/// <summary>One repo at the tree's top: its open tickets, its leaves and how many are done, and how many roots it has.</summary>
public sealed record TicketTreeRepo(string Repo, int Open, int Leaves, int LeavesDone, double Progress, int Roots);

/// <summary>
/// The ticketTree slice (M.ORCH-T3872): every repo, and the children of whatever is expanded (a repo's roots, a ticket's children)
/// in tree order, each naming its parent, so thousands of tickets stay a small slice. <see cref="Expanded"/> is each login's
/// expanded repos and tickets, by login email ("" for the global login).
/// </summary>
public sealed record TicketTreeSlice(IReadOnlyList<TicketTreeRepo> Repos, IReadOnlyList<TicketTreeNode> Nodes,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Expanded)
{
    public static TicketTreeSlice Empty { get; } = new([], [], new Dictionary<string, IReadOnlyList<string>>());
}

/// <summary>What the tree is built from: every ticket's row, the requires links (from requires to), the estimates and who works
/// what, as the ticket database holds them.</summary>
public sealed record TicketTreeData(IReadOnlyList<TicketRow> Rows, IReadOnlyList<(string From, string To)> Requires,
    IReadOnlyDictionary<string, long> Estimates, IReadOnlyDictionary<string, TicketWork> Work)
{
    public static TicketTreeData Empty { get; } = new([], [], new Dictionary<string, long>(), new Dictionary<string, TicketWork>());
}

/// <summary>Builds the ticketTree slice from <see cref="TicketTreeData"/> (M.ORCH-T3872).</summary>
public static class TicketTree
{
    /// <summary>The slice: every repo with a ticket, and the children of each id in <paramref name="expanded"/> (any login's) under
    /// an expanded parent. A root is a ticket with no parent in the data; roots whose whole subtree is done are left out. A
    /// session's node comes from <paramref name="nodeOf"/>.</summary>
    public static TicketTreeSlice Build(TicketTreeData data, IReadOnlyDictionary<string, IReadOnlyList<string>> expanded,
        Func<string, string?>? nodeOf = null)
    {
        var rows = data.Rows.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var children = rows.Values.Where(r => r.Parent is { } p && rows.ContainsKey(p))
            .ToLookup(r => r.Parent!, StringComparer.OrdinalIgnoreCase);
        var requires = data.Requires.ToLookup(l => l.From, l => l.To, StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, (int Leaves, int Done)>(StringComparer.OrdinalIgnoreCase);
        var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        (int Leaves, int Done) Count(string id, HashSet<string> seen)
        {
            if (counts.TryGetValue(id, out var known)) return known;
            var row = rows[id];
            var kids = children[id].Where(c => seen.Add(c.Id)).ToList();
            var result = kids.Count == 0 ? (1, IsOpen(row) ? 0 : 1) : (0, 0);
            foreach (var kid in kids)
            {
                var (l, d) = Count(kid.Id, seen);
                result = (result.Item1 + l, result.Item2 + d);
            }
            if (IsOpen(row) || kids.Any(k => open.Contains(k.Id))) open.Add(id);
            return counts[id] = result;
        }

        foreach (var id in rows.Keys) Count(id, new(StringComparer.OrdinalIgnoreCase) { id });

        var anyExpanded = expanded.Values.SelectMany(v => v).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<TicketTreeNode>();
        var repos = new List<TicketTreeRepo>();
        foreach (var repo in rows.Values.GroupBy(r => r.Repo, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var roots = Ordered(repo.Where(r => r.Parent is not { } p || !rows.ContainsKey(p)).Where(r => open.Contains(r.Id))).ToList();
            var leaves = roots.Sum(r => counts[r.Id].Leaves);
            var done = roots.Sum(r => counts[r.Id].Done);
            repos.Add(new(repo.Key, repo.Count(IsOpen), leaves, done, Fraction(done, leaves), roots.Count));
            if (anyExpanded.Contains(repo.Key)) Add(roots, null, new(StringComparer.OrdinalIgnoreCase));
        }
        return new(repos, nodes, expanded);

        void Add(IEnumerable<TicketRow> level, string? parent, HashSet<string> path)
        {
            foreach (var row in level)
            {
                var kids = children[row.Id].Where(k => !path.Contains(k.Id)).ToList();
                var blockers = requires[row.Id].Where(to => IsOpen(row) && rows.TryGetValue(to, out var r) && IsOpen(r))
                    .Select(to => rows[to].Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var (leaves, done) = counts[row.Id];
                var work = data.Work.GetValueOrDefault(row.Id) is { IsWorking: true } w ? new TicketWorker(w.Login, w.Session, w.Session is { } s ? nodeOf?.Invoke(s) : null) : null;
                nodes.Add(new(row.Id, row.Repo, parent, string.IsNullOrWhiteSpace(row.Name) ? row.Summary : row.Name!, row.Level, row.Status, row.Approval,
                    row.Priority, data.Estimates.TryGetValue(row.Id, out var estimate) ? estimate : null, blockers.Count > 0, blockers,
                    leaves, done, Fraction(done, leaves), kids.Count, kids.Count > 0, work));
                if (kids.Count > 0 && anyExpanded.Contains(row.Id)) Add(Ordered(kids), row.Id, [.. path, row.Id]);
            }
        }
    }

    private static bool IsOpen(TicketRow row) => string.Equals(row.Status, TicketRules.Open, StringComparison.OrdinalIgnoreCase);

    private static double Fraction(int done, int of) => of == 0 ? 0 : (double)done / of;

    /// <summary>Open first, then the higher priority, then the ticket's number.</summary>
    private static IEnumerable<TicketRow> Ordered(IEnumerable<TicketRow> rows) =>
        rows.OrderBy(r => IsOpen(r) ? 0 : 1).ThenByDescending(r => r.Priority).ThenBy(r => TicketRules.ParseNumber(r.Id) ?? int.MaxValue)
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase);
}
