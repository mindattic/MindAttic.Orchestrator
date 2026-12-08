using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Tabs;

/// <summary>
/// Every login's tabs, their order, status, colour and title, and the moves between logins in flight (M.ORCH-T3680): the
/// UI-neutral state behind the tab strip and the login tree. A tab's place is a <see cref="FractionalIndex"/> key, so moving one
/// changes only that tab; ties sort by tab id, so every host shows the same order. Logins and tab ids compare ignoring case.
/// <see cref="Slice"/> is what a host publishes as the tabs slice (<see cref="IUiSliceSource"/>, M.ORCH-T3646).
/// </summary>
public sealed class TabsModel(PendingMoveSet? moves = null) : IUiSliceSource
{
    private readonly Dictionary<string, Dictionary<string, TabEntry>> logins = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The moves sent but not landed yet.</summary>
    public PendingMoveSet Moves { get; } = moves ?? new PendingMoveSet();

    /// <summary>The other mesh machines' CLIs opened as tabs here.</summary>
    public PeerTabSet Peers { get; } = new();

    /// <summary>Raised after any tab changes.</summary>
    public event Action? Changed;

    /// <summary>Adds <paramref name="tab"/> to <paramref name="login"/>'s tabs, or replaces the one with its id (keeping that
    /// one's place). A new tab without a valid order key goes last.</summary>
    public TabEntry Put(string login, TabEntry tab)
    {
        TabEntry put;
        lock (logins)
        {
            Remove(tab.Id, out var was);
            var tabs = TabsOf(login);
            var order = FractionalIndex.IsValid(tab.Order) ? tab.Order
                : was is not null && string.Equals(was.Value.Login, login, StringComparison.OrdinalIgnoreCase) ? was.Value.Tab.Order
                : FractionalIndex.After(Last(tabs));
            tabs[tab.Id] = put = tab with { Order = order };
        }
        Changed?.Invoke();
        return put;
    }

    /// <summary>Drops the tab <paramref name="tabId"/>; false when there was none.</summary>
    public bool Close(string tabId)
    {
        bool removed;
        lock (logins) removed = Remove(tabId, out _);
        if (removed) Changed?.Invoke();
        return removed;
    }

    /// <summary>The login showing tab <paramref name="tabId"/>, null when none does.</summary>
    public string? LoginOf(string tabId)
    {
        lock (logins) return Find(tabId)?.Login;
    }

    /// <summary>The tab <paramref name="tabId"/>, null when none.</summary>
    public TabEntry? Get(string tabId)
    {
        lock (logins) return Find(tabId)?.Tab;
    }

    /// <summary>Renames tab <paramref name="tabId"/>; false when there is none or the title is unchanged.</summary>
    public bool Rename(string tabId, string title) => Change(tabId, t => t with { Title = title });

    /// <summary>Gives tab <paramref name="tabId"/> its own colour ("#RRGGBB"), or its login's again (null).</summary>
    public bool Recolor(string tabId, string? color) => Change(tabId, t => t with { Color = color });

    /// <summary>Sets tab <paramref name="tabId"/>'s status.</summary>
    public bool SetStatus(string tabId, TabState status) => Change(tabId, t => t with { Status = status });

    /// <summary>Moves tab <paramref name="tabId"/> to <paramref name="toLogin"/>'s tabs, between the tabs
    /// <paramref name="afterTabId"/> and <paramref name="beforeTabId"/> there (either null: that end of the list; both null:
    /// last). The same login reorders it. False when there is no such tab or a neighbour isn't on that login.</summary>
    public bool Move(string tabId, string toLogin, string? afterTabId = null, string? beforeTabId = null)
    {
        lock (logins)
        {
            if (Find(tabId) is not { } from) return false;
            var tabs = TabsOf(toLogin);
            var sorted = Sorted(tabs.Values.Where(t => !string.Equals(t.Id, tabId, StringComparison.OrdinalIgnoreCase)));
            int Index(string id) => sorted.FindIndex(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            string? lo, hi;
            if (afterTabId is not null)
            {
                var i = Index(afterTabId);
                if (i < 0) return false;
                lo = sorted[i].Order;
                hi = i + 1 < sorted.Count ? sorted[i + 1].Order : null;
            }
            else if (beforeTabId is not null)
            {
                var i = Index(beforeTabId);
                if (i < 0) return false;
                lo = i > 0 ? sorted[i - 1].Order : null;
                hi = sorted[i].Order;
            }
            else
            {
                lo = sorted.Count > 0 ? sorted[^1].Order : null;
                hi = null;
            }
            var order = lo is not null && hi is not null && string.CompareOrdinal(lo, hi) >= 0 ? lo : FractionalIndex.Between(lo, hi);
            Remove(tabId, out _);
            TabsOf(toLogin)[from.Tab.Id] = from.Tab with { Order = order };
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Makes the model hold exactly <paramref name="all"/> (M.ORCH-T3778): a host's tab strip as it is now, each login's
    /// tabs in their order. A tab missing from it closes. A listed tab keeps its order key while that still sorts it after the tab
    /// before it on the same login; otherwise it gets a key between that tab and the next one, so only tabs that moved change keys.
    /// The order keys given are ignored, and a tab id listed twice counts once. Raises <see cref="Changed"/> once, only when
    /// something changed; returns whether it did.</summary>
    public bool Mirror(IEnumerable<LoginTabs> all)
    {
        lock (logins)
        {
            var next = new Dictionary<string, Dictionary<string, TabEntry>>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (login, listed) in all)
            {
                var tabs = listed.Where(t => seen.Add(t.Id)).ToList();
                if (tabs.Count == 0) continue;
                if (!next.TryGetValue(login, out var into)) next[login] = into = new(StringComparer.OrdinalIgnoreCase);
                string? KeptOrder(int i) => Find(tabs[i].Id) is { } at && string.Equals(at.Login, login, StringComparison.OrdinalIgnoreCase)
                    && FractionalIndex.IsValid(at.Tab.Order) ? at.Tab.Order : null;
                var prev = into.Count == 0 ? null : Sorted(into.Values)[^1].Order;
                for (var i = 0; i < tabs.Count; i++)
                {
                    var order = KeptOrder(i) is { } kept && (prev is null || string.CompareOrdinal(kept, prev) > 0) ? kept
                        : FractionalIndex.Between(prev, i + 1 < tabs.Count && KeptOrder(i + 1) is { } hi && (prev is null || string.CompareOrdinal(hi, prev) > 0) ? hi : null);
                    into[tabs[i].Id] = tabs[i] with { Order = order };
                    prev = order;
                }
            }
            if (Same(logins, next)) return false;
            logins.Clear();
            foreach (var (login, tabs) in next) logins[login] = tabs;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary><paramref name="login"/>'s tabs in order.</summary>
    public IReadOnlyList<TabEntry> TabsFor(string login)
    {
        lock (logins) return logins.TryGetValue(login, out var tabs) ? Sorted(tabs.Values) : [];
    }

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Tabs;

    object IUiSliceSource.Slice() => Slice();

    /// <summary>A tab or a move in flight changed.</summary>
    event Action? IUiSliceSource.Changed
    {
        add { Changed += value; Moves.Changed += value; }
        remove { Changed -= value; Moves.Changed -= value; }
    }

    /// <summary>The tabs slice: every login with a tab, by login, each one's tabs in order, and the moves in flight.</summary>
    public TabsSlice Slice()
    {
        List<LoginTabs> all;
        lock (logins)
            all = [.. logins.Where(kv => kv.Value.Count > 0).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new LoginTabs(kv.Key, Sorted(kv.Value.Values)))];
        return new TabsSlice(all, [.. Moves.Snapshot().Select(PendingTabMove.Of)]);
    }

    private bool Change(string tabId, Func<TabEntry, TabEntry> change)
    {
        lock (logins)
        {
            if (Find(tabId) is not { } at) return false;
            var next = change(at.Tab);
            if (next == at.Tab) return false;
            logins[at.Login][at.Tab.Id] = next;
        }
        Changed?.Invoke();
        return true;
    }

    private Dictionary<string, TabEntry> TabsOf(string login)
    {
        if (!logins.TryGetValue(login, out var tabs)) logins[login] = tabs = new(StringComparer.OrdinalIgnoreCase);
        return tabs;
    }

    private (string Login, TabEntry Tab)? Find(string tabId)
    {
        foreach (var (login, tabs) in logins)
            if (tabs.TryGetValue(tabId, out var tab)) return (login, tab);
        return null;
    }

    private bool Remove(string tabId, out (string Login, TabEntry Tab)? was)
    {
        was = Find(tabId);
        return was is { } w && logins[w.Login].Remove(w.Tab.Id);
    }

    private static bool Same(Dictionary<string, Dictionary<string, TabEntry>> a, Dictionary<string, Dictionary<string, TabEntry>> b)
    {
        var nonEmpty = a.Where(kv => kv.Value.Count > 0).ToList();
        if (nonEmpty.Count != b.Count) return false;
        foreach (var (login, tabs) in nonEmpty)
        {
            if (!b.TryGetValue(login, out var other) || other.Count != tabs.Count) return false;
            foreach (var (id, tab) in tabs)
                if (!other.TryGetValue(id, out var was) || was != tab) return false;
        }
        return true;
    }

    private static string? Last(Dictionary<string, TabEntry> tabs) => tabs.Count == 0 ? null : Sorted(tabs.Values)[^1].Order;

    private static List<TabEntry> Sorted(IEnumerable<TabEntry> tabs) => [.. FractionalIndex.Sort(tabs, t => t.Order, t => t.Id)];
}
