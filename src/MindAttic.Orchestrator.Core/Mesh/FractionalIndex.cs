namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Order keys for the shared UI state's lists (M.ORCH-T3025, docs/research/MESH_UI_SYNC.md section 3.2, after Wallace 2019):
/// an item's <c>tab/{id}/order</c>, <c>group/{id}/order</c> or <c>sidebar/panel/{panel}/order</c> is a string that sorts by
/// ordinal comparison between its neighbours', so moving one item writes one row and nothing is renumbered. A key is a base-62
/// fraction after an implied "0.": digits <c>0-9A-Za-z</c> (ascending in ordinal order), never empty, never ending in <c>0</c>,
/// so there is always room before and after it. The same neighbours always give the same key, so two nodes inserting at the
/// same spot at once write equal keys; <see cref="Compare"/> breaks that tie by item key, so every node shows the same order.
/// </summary>
public static class FractionalIndex
{
    public const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>
    /// A key that sorts after <paramref name="before"/> and before <paramref name="after"/>; null means the start or the end of
    /// the list, so <c>Between(null, null)</c> is the first item's key. Throws <see cref="ArgumentException"/> for a key that is
    /// not valid or when <paramref name="before"/> does not sort before <paramref name="after"/> (two tied items have no key
    /// between them: move one of them first).
    /// </summary>
    public static string Between(string? before, string? after)
    {
        if (before is not null) Require(before, nameof(before));
        if (after is not null) Require(after, nameof(after));
        if (before is not null && after is not null && string.CompareOrdinal(before, after) >= 0)
            throw new ArgumentException($"'{before}' does not sort before '{after}'.", nameof(before));
        return Midpoint(before ?? "", after);
    }

    /// <summary>A key that sorts before <paramref name="first"/> (or the first item's key when the list is empty).</summary>
    public static string Before(string? first) => Between(null, first);

    /// <summary>A key that sorts after <paramref name="last"/> (or the first item's key when the list is empty).</summary>
    public static string After(string? last) => Between(last, null);

    /// <summary><paramref name="count"/> ascending keys, as for a list written for the first time.</summary>
    public static IReadOnlyList<string> Sequence(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var keys = new List<string>(count);
        Spread(null, null, count, keys);
        return keys;
    }

    /// <summary>Whether <paramref name="key"/> is a valid order key.</summary>
    public static bool IsValid(string? key) =>
        !string.IsNullOrEmpty(key) && key[^1] != Digits[0] && key.All(c => Digits.Contains(c));

    /// <summary>
    /// Orders two items by order key (ordinal), then by item key (ordinal) when the order keys are equal, so items inserted at
    /// the same spot on two nodes at once sort the same everywhere.
    /// </summary>
    public static int Compare(string orderA, string keyA, string orderB, string keyB)
    {
        var byOrder = string.CompareOrdinal(orderA, orderB);
        return byOrder != 0 ? byOrder : string.CompareOrdinal(keyA, keyB);
    }

    /// <summary>Sorts <paramref name="items"/> by <see cref="Compare"/>.</summary>
    public static IReadOnlyList<T> Sort<T>(IEnumerable<T> items, Func<T, string> orderOf, Func<T, string> keyOf) =>
        items.OrderBy(orderOf, StringComparer.Ordinal).ThenBy(keyOf, StringComparer.Ordinal).ToList();

    private static void Spread(string? before, string? after, int count, List<string> into)
    {
        if (count == 0) return;
        var middle = Between(before, after);
        Spread(before, middle, (count - 1) / 2, into);
        into.Add(middle);
        Spread(middle, after, count - 1 - (count - 1) / 2, into);
    }

    private static void Require(string key, string name)
    {
        if (!IsValid(key)) throw new ArgumentException($"'{key}' is not an order key.", name);
    }

    private static string Midpoint(string a, string? b)
    {
        if (b is not null)
        {
            var n = 0;
            while (n < b.Length && (n < a.Length ? a[n] : Digits[0]) == b[n]) n++;
            if (n > 0) return b[..n] + Midpoint(n < a.Length ? a[n..] : "", b[n..]);
        }

        var low = a.Length > 0 ? Digits.IndexOf(a[0]) : 0;
        var high = b is not null ? Digits.IndexOf(b[0]) : Digits.Length;
        if (high - low > 1) return Digits[(low + high + 1) / 2].ToString();
        if (b is not null && b.Length > 1) return b[..1];
        return Digits[low] + Midpoint(a.Length > 1 ? a[1..] : "", null);
    }
}
