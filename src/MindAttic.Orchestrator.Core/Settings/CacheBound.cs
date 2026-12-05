using System.Collections.Concurrent;

namespace MindAttic.Orchestrator.Settings;

/// <summary>
/// A ceiling for the process-wide static caches keyed by a path or connection string, which otherwise only ever grow (one entry
/// per login folder, store or server ever seen; M.ORCH-T3186). Every such cache holds only what can be read again, so once one
/// passes its ceiling the others go and the entry just added stays: the next use of a dropped one rebuilds it.
/// </summary>
internal static class CacheBound
{
    /// <summary>The most entries a keyed static cache keeps: far more than any install has logins, stores or servers.</summary>
    internal const int Max = 256;

    /// <summary>Drops every entry of <paramref name="cache"/> but <paramref name="keep"/> once it holds more than
    /// <paramref name="max"/>.</summary>
    internal static void Trim<TValue>(ConcurrentDictionary<string, TValue> cache, string keep, int max = Max)
    {
        if (cache.Count <= max) return;
        foreach (var key in cache.Keys)
            if (!cache.Comparer.Equals(key, keep)) cache.TryRemove(key, out _);
    }

    /// <summary>Drops every entry of <paramref name="cache"/> but <paramref name="keep"/> once it holds more than
    /// <paramref name="max"/>. The caller holds the dictionary's lock.</summary>
    internal static void Trim<TValue>(Dictionary<string, TValue> cache, string keep, int max = Max)
    {
        if (cache.Count <= max) return;
        foreach (var key in cache.Keys.ToList())
            if (!cache.Comparer.Equals(key, keep)) cache.Remove(key);
    }

    /// <summary>Drops every entry of <paramref name="set"/> but <paramref name="keep"/> once it holds more than
    /// <paramref name="max"/>. The caller holds the set's lock.</summary>
    internal static void Trim(HashSet<string> set, string keep, int max = Max)
    {
        if (set.Count <= max) return;
        set.RemoveWhere(key => !set.Comparer.Equals(key, keep));
    }
}
