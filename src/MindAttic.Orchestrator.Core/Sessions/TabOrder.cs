namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// The one mesh-wide rule a new tab is placed by (M.ORCH-T2802), local and mirrored alike, so every dashboard in the mesh lists
/// the same CLIs in the same order: by login, then by when its session started, ties broken by its session key
/// (<c>gateway/id</c>). A new tab goes in just before the first tab already shown that sorts after it, never by moving the tabs
/// already there, so an order the person dragged into place is kept; tabs whose place isn't known are passed over.
/// </summary>
public static class TabOrder
{
    /// <summary>Where a tab sorts: its CLI's login (null is the global login, after every named one), when its session started
    /// (UTC; <see cref="DateTime.MinValue"/> while unknown, which sorts after every known time) and its session key.</summary>
    public readonly record struct Place(string? Login, DateTime StartedUtc, string Key);

    /// <summary>The mesh-wide rule: login (case-insensitive, null last), then start time (unknown last), then session key
    /// (case-insensitive ordinal).</summary>
    public static int Compare(Place a, Place b)
    {
        if (a.Login is null != b.Login is null) return a.Login is null ? 1 : -1;
        var login = string.Compare(a.Login, b.Login, StringComparison.OrdinalIgnoreCase);
        if (login != 0) return login;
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
}
