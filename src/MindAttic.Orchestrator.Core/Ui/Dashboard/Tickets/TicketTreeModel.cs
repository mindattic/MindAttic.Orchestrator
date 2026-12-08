using MindAttic.Tickets.Data;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tickets;

/// <summary>
/// The ticket hierarchy UiHost publishes at ticketTree (M.ORCH-T3872): each repo's epics > features > stories > tasks, read
/// read-only from the workspace's ticket database through the process's <see cref="TicketCache"/> as the other readers do, and read
/// again only when the store's change version moved (<see cref="Refresh()"/>; <see cref="WatchAsync"/> looks every
/// <see cref="Every"/>, one scalar query while nothing changed). Only expanded nodes' children are in the slice; each login
/// expands and collapses its own (<see cref="Expand"/>, <see cref="Collapse"/>).
/// </summary>
public sealed class TicketTreeModel(string? workspaceRoot = null, Func<string, string?>? nodeOf = null) : IUiSliceSource
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, HashSet<string>> expanded = new(StringComparer.OrdinalIgnoreCase);
    private TicketTreeData data = TicketTreeData.Empty;
    private TicketTreeSlice current = TicketTreeSlice.Empty;
    private long? version;

    /// <summary>How often <see cref="WatchAsync"/> looks at the store's change version.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The slice as last built.</summary>
    public TicketTreeSlice Current => Volatile.Read(ref current);

    /// <inheritdoc />
    public event Action? Changed;

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.TicketTree;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Takes <paramref name="next"/> as the tickets and rebuilds the slice.</summary>
    public void Load(TicketTreeData next)
    {
        lock (gate) data = next;
        Rebuild();
    }

    /// <summary>Reads the ticket database again when its change version moved; whether it did. No database (tickets still in the
    /// story files) is nothing to read.</summary>
    public bool Refresh()
    {
        using var db = TicketsDb.OpenIfMigrated(workspaceRoot);
        return db is not null && Refresh(db);
    }

    /// <inheritdoc cref="Refresh()"/>
    public bool Refresh(TicketsDb db)
    {
        var now = db.CurrentVersion();
        if (now != 0 && now == version) return false;
        var cache = TicketCache.For(workspaceRoot);
        cache.Refresh(db);
        Load(new([.. cache.Snapshot.Rows.Values],
            [.. db.AllLinks().Where(l => l.Kind == "requires").Select(l => (l.From, l.To))],
            db.Estimates(), db.WorkStates()));
        version = now;
        return true;
    }

    /// <summary>Calls <see cref="Refresh()"/> every <see cref="Every"/> until <paramref name="cancellationToken"/> ends it; a read
    /// that fails is tried again next time.</summary>
    public async Task WatchAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try { await Task.Run(Refresh, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is not OutOfMemoryException) { OrchestratorLog.For("TicketTree").Warning("Ticket tree not read: {Message}", e.Message); }
            try { await Task.Delay(Every, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Expands repo or ticket <paramref name="id"/> for <paramref name="login"/> (null: the global login); whether it
    /// wasn't already.</summary>
    public bool Expand(string? login, string id) => Change(login, set => set.Add(id.Trim()));

    /// <summary>Expands ticket <paramref name="id"/>'s repo and every ancestor for <paramref name="login"/> (M.ORCH-T4062), so the slice
    /// loads it though nothing showed it yet; its repo and parent chain (root first), or null when the tickets hold no such id.</summary>
    public Contract.TicketReveal? Reveal(string? login, string id)
    {
        string repo;
        List<string> ancestors = [];
        lock (gate)
        {
            var rows = data.Rows.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (!rows.TryGetValue(id.Trim(), out var row)) return null;
            repo = row.Repo;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.Id };
            for (var parent = row.Parent; parent is not null && rows.TryGetValue(parent, out var up) && seen.Add(up.Id); parent = up.Parent)
                ancestors.Insert(0, up.Id);
        }
        Change(login, set =>
        {
            var changed = set.Add(repo);
            foreach (var ancestor in ancestors) changed |= set.Add(ancestor);
            return changed;
        });
        return new(repo, ancestors);
    }

    /// <summary>Collapses <paramref name="id"/> for <paramref name="login"/>; whether it was expanded.</summary>
    public bool Collapse(string? login, string id) => Change(login, set => set.Remove(id.Trim()));

    private bool Change(string? login, Func<HashSet<string>, bool> change)
    {
        lock (gate)
        {
            var key = login?.Trim().ToLowerInvariant() ?? "";
            if (!expanded.TryGetValue(key, out var set)) expanded[key] = set = new(StringComparer.OrdinalIgnoreCase);
            if (!change(set)) return false;
            if (set.Count == 0) expanded.Remove(key);
        }
        Rebuild();
        return true;
    }

    private void Rebuild()
    {
        TicketTreeSlice next;
        lock (gate)
            next = TicketTree.Build(data, expanded.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)[.. e.Value.Order(StringComparer.OrdinalIgnoreCase)]), nodeOf);
        Volatile.Write(ref current, next);
        Changed?.Invoke();
    }
}
