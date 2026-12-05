namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// The one mesh-wide rule a new tab is placed by (M.ORCH-T2802), local and mirrored alike, so every dashboard in the mesh lists
/// the same CLIs in the same order: by login, then by its repo's family (M.ORCH-T2913: the dotted prefix, so every
/// Dissertation.* CLI sits together, likewise REA.* and GTFO.*), then by when its session started, ties broken by its session
/// key (<c>gateway/id</c>). A new tab goes in just before the first tab already shown that sorts after it, never by moving the
/// tabs already there, so an order the person dragged into place is kept; tabs whose place isn't known are passed over.
/// </summary>
public static class TabOrder
{
    /// <summary>Where a tab sorts: its CLI's login (null is the global login, after every named one), when its session started
    /// (UTC; <see cref="DateTime.MinValue"/> while unknown, which sorts after every known time), its session key and its repo
    /// (null or empty for a CLI in no repo, after every repo's family).</summary>
    public readonly record struct Place(string? Login, DateTime StartedUtc, string Key, string? Repo = null);

    /// <summary>A repo's family (M.ORCH-T2913): its name up to the first dot, lower-cased ("Dissertation.Web" and "Dissertation"
    /// are both "dissertation"); empty for no repo.</summary>
    public static string Family(string? repo)
    {
        var name = (repo ?? "").Trim();
        var dot = name.IndexOf('.');
        return (dot > 0 ? name[..dot] : name).ToLowerInvariant();
    }

    /// <summary>The mesh-wide rule: login (case-insensitive, null last), then repo family (ordinal, no repo last), then start time
    /// (unknown last), then session key (case-insensitive ordinal).</summary>
    public static int Compare(Place a, Place b)
    {
        if (a.Login is null != b.Login is null) return a.Login is null ? 1 : -1;
        var login = string.Compare(a.Login, b.Login, StringComparison.OrdinalIgnoreCase);
        if (login != 0) return login;
        string fa = Family(a.Repo), fb = Family(b.Repo);
        if (fa.Length == 0 != (fb.Length == 0)) return fa.Length == 0 ? 1 : -1;
        var family = string.CompareOrdinal(fa, fb);
        if (family != 0) return family;
        var started = When(a).CompareTo(When(b));
        if (started != 0) return started;
        return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime When(Place p) =>
        p.StartedUtc == default ? DateTime.MaxValue : p.StartedUtc.Kind == DateTimeKind.Local ? p.StartedUtc.ToUniversalTime() : p.StartedUtc;

    /// <summary>The index in <paramref name="shown"/> (the tabs as listed now, a null for one whose place isn't known) that
    /// <paramref name="added"/> goes in at: just before the first known tab that sorts after it, or the end when none does.</summary>
    public static int IndexFor(IReadOnlyList<Place?> shown, Place added)
    {
        for (var i = 0; i < shown.Count; i++)
            if (shown[i] is { } p && Compare(p, added) > 0) return i;
        return shown.Count;
    }

    /// <summary><paramref name="places"/> in the rule's order (stable): how a fresh dashboard lists them.</summary>
    public static IReadOnlyList<Place> Sorted(IEnumerable<Place> places) =>
        [.. places.Order(Comparer<Place>.Create(Compare))];

    /// <summary>The shared UI state's key for where the tab of session <paramref name="sessionKey"/> (<c>gateway/id</c>) sits
    /// (M.ORCH-T2944): <c>tab/{gateway|id}/order</c>, the same on every node that lists it.</summary>
    public static string SharedKey(string sessionKey) => Mesh.MeshUiKeys.TabField(sessionKey.Replace('/', '|'), "order");

    /// <summary>Whether <paramref name="key"/> is a tab's shared order key.</summary>
    public static bool IsSharedKey(string key) =>
        key.StartsWith(Mesh.MeshUiKeys.Tab, StringComparison.Ordinal) && key.EndsWith("/order", StringComparison.Ordinal);

    /// <summary>The order key a shared row's value (a JSON string) holds; null for none or for a value that isn't one.</summary>
    public static string? OrderFrom(string? json)
    {
        if (json is null) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<string>(json) is { } o && Mesh.FractionalIndex.IsValid(o) ? o : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The shared row's value for order key <paramref name="order"/>.</summary>
    public static string ValueOf(string order) => System.Text.Json.JsonSerializer.Serialize(order);

    /// <summary>
    /// <paramref name="items"/> (as listed now) laid out by the shared order (M.ORCH-T2944): the slots of the items that have a
    /// valid order key in <paramref name="orderOf"/> are refilled with those items in <see cref="Mesh.FractionalIndex.Compare"/>
    /// order, ties by session key; an item without one (a tab only this node has, or one nobody has dragged) keeps its slot.
    /// </summary>
    public static IReadOnlyList<T> Arrange<T>(IReadOnlyList<T> items, Func<T, string?> keyOf, Func<string, string?> orderOf)
    {
        var shared = new List<(int Slot, T Item, string Key, string Order)>();
        for (var i = 0; i < items.Count; i++)
            if (keyOf(items[i]) is { } key && orderOf(key) is { } order && Mesh.FractionalIndex.IsValid(order))
                shared.Add((i, items[i], key, order));
        if (shared.Count < 2) return items;
        var sorted = shared.Order(Comparer<(int Slot, T Item, string Key, string Order)>.Create((a, b) =>
            Mesh.FractionalIndex.Compare(a.Order, a.Key, b.Order, b.Key))).ToList();
        var result = items.ToArray();
        for (var i = 0; i < shared.Count; i++) result[shared[i].Slot] = sorted[i].Item;
        return result;
    }

    /// <summary>
    /// The shared order keys to write after a drag left the tabs as <paramref name="keys"/> (session keys in their new order, a
    /// null for one with none, such as a Launcher menu) with <paramref name="moved"/> the one dragged (M.ORCH-T2944): one key
    /// between its neighbours' when both sides already sort around it, so a move writes one row; else a fresh ascending key
    /// for every tab.
    /// </summary>
    public static IReadOnlyList<(string Key, string Order)> Moved(IReadOnlyList<string?> keys, string moved, Func<string, string?> orderOf)
    {
        var listed = keys.OfType<string>().ToList();
        var at = listed.IndexOf(moved);
        if (at < 0) return [];
        string? Valid(string k) => orderOf(k) is { } o && Mesh.FractionalIndex.IsValid(o) ? o : null;
        var orders = listed.Select(Valid).ToList();
        var others = orders.Where((_, i) => i != at).ToList();
        var ascending = others.All(o => o is not null)
            && others.Zip(others.Skip(1)).All(p => string.CompareOrdinal(p.First, p.Second) < 0);
        if (ascending)
        {
            var before = at > 0 ? orders[at - 1] : null;
            var after = at < orders.Count - 1 ? orders[at + 1] : null;
            if (before is null || after is null || string.CompareOrdinal(before, after) < 0)
                return [(moved, Mesh.FractionalIndex.Between(before, after))];
        }
        var fresh = Mesh.FractionalIndex.Sequence(listed.Count);
        return [.. listed.Select((k, i) => (k, fresh[i]))];
    }
}
