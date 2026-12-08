namespace MindAttic.Orchestrator.Ui.Dashboard.Notices;

/// <summary>
/// The CLIs waiting on the person (M.ORCH-T3500): each found waiting keeps the time this dashboard first saw it waiting, and they
/// are listed oldest wait first; the tab strip's "N waiting" and Ctrl+J read them.
/// </summary>
public sealed class WaitingClis
{
    private readonly Dictionary<string, DateTime> since = new(StringComparer.Ordinal);

    /// <summary>The waiting slice as <see cref="Update"/> last found it (M.ORCH-T3772).</summary>
    public UiSliceValue<WaitingSlice> Source { get; } = new(Contract.OrchestratorStatePaths.Waiting, WaitingSlice.Of([]));

    /// <summary>The CLIs waiting now (<paramref name="keys"/>), each with since when, oldest wait first (ties by key); a key no longer
    /// waiting forgets its time, so waiting again starts a new wait at <paramref name="nowUtc"/>.</summary>
    public List<(string Key, DateTime SinceUtc)> Update(IEnumerable<string> keys, DateTime nowUtc)
    {
        var found = keys.Distinct(StringComparer.Ordinal).ToList();
        foreach (var key in since.Keys.Where(k => !found.Contains(k, StringComparer.Ordinal)).ToList()) since.Remove(key);
        List<(string Key, DateTime SinceUtc)> waiting = [.. found.Select(k => (k, since.TryGetValue(k, out var at) ? at : since[k] = nowUtc))
            .OrderBy(w => w.Item2).ThenBy(w => w.k, StringComparer.Ordinal)];
        Source.Set(WaitingSlice.Of([.. waiting.Select(w => w.Key)]));
        return waiting;
    }

    /// <summary>Which of <paramref name="keys"/> (longest wait first) to show next: the one after <paramref name="shown"/> when it
    /// is one of them, wrapping to the first; otherwise the first. Null when none waits.</summary>
    public static int? NextIndex(IReadOnlyList<string> keys, string? shown)
    {
        if (keys.Count == 0) return null;
        var at = shown is null ? -1 : keys.ToList().IndexOf(shown);
        return at < 0 ? 0 : (at + 1) % keys.Count;
    }

    /// <summary>"N waiting", empty while none is.</summary>
    public static string Text(int count) => count > 0 ? $"{count} waiting" : "";

    /// <summary>The "N waiting" badge's accessible name and callout.</summary>
    public static string ToolTip(int count) => count switch
    {
        <= 0 => "",
        1 => "1 CLI is waiting on you: show it (Ctrl+J)",
        var n => $"{n} CLIs are waiting on you: show the one waiting longest, then the next (Ctrl+J)",
    };
}
