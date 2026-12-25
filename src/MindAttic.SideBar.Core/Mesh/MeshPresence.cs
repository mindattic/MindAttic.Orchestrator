using System.Text.Json;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// Which CLI each dashboard shows (M.ORCH-T2959, docs/research/MESH_UI_SYNC.md section 5): each node writes its own
/// <c>presence/{machine}</c> row through its <see cref="MeshUiReplica"/>, so it reaches the other dashboards by the shared UI state's
/// push path, as <c>{focused, open, at}</c>. It is a mark of what that node shows, never applied as anyone's selection. A node clears
/// its row when it shows no CLI, has been idle past <see cref="Settings.OrchestratorSettings.PresenceIdleMinutes"/>, closes or leaves
/// the mesh; it renews it a few times within <see cref="Settings.OrchestratorSettings.PresenceExpirySeconds"/>, and a row older than
/// that (a node that crashed or lost the mesh) is ignored by every reader, as is a machine no longer in the mesh.
/// </summary>
public static class MeshPresence
{
    /// <summary>One node's published view: the CLI it has on screen (a hosted session id, null when none), the ones it has open,
    /// and when it wrote this (UTC).</summary>
    public sealed record Entry(string Machine, string? Focused, IReadOnlyList<string> Open, DateTime At)
    {
        /// <summary>Every CLI one of the machine's windows has on screen (M.ORCH-T4851: each window selects on its own); a row
        /// written before that names only <see cref="Focused"/>.</summary>
        public IReadOnlyList<string> Shown { get; init; } = Focused is null ? [] : [Focused];
    }

    private sealed record Wire(string? Focused, string[] Open, DateTime At, string[]? Shown = null);

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    /// <summary>The row's JSON value for <paramref name="focused"/> and <paramref name="open"/> written at <paramref name="at"/>.</summary>
    public static string Value(string? focused, IEnumerable<string> open, DateTime at, IEnumerable<string>? shown = null)
    {
        string[]? all = shown is null ? null : [.. shown.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return JsonSerializer.Serialize(new Wire(focused, [.. open.Distinct(StringComparer.Ordinal)], at.ToUniversalTime(), all is { Length: > 0 } ? all : null), json);
    }

    /// <summary><paramref name="machine"/>'s entry from its row's value; null for none, a tombstone or one that doesn't parse.</summary>
    public static Entry? Parse(string machine, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            if (JsonSerializer.Deserialize<Wire>(value, json) is not { } w) return null;
            var entry = new Entry(machine, string.IsNullOrEmpty(w.Focused) ? null : w.Focused, w.Open ?? [], DateTime.SpecifyKind(w.At, DateTimeKind.Utc));
            return w.Shown is { Length: > 0 } shown ? entry with { Shown = shown } : entry;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Every other node's live entry in <paramref name="rows"/> (a replica's): not <paramref name="self"/>, written within
    /// <paramref name="expirySeconds"/> of <paramref name="now"/>, and, when <paramref name="members"/> is given, still in the mesh.</summary>
    public static IReadOnlyList<Entry> Others(IReadOnlyDictionary<string, MeshUiState.Row> rows, string? self, DateTime now, int expirySeconds,
        IEnumerable<string>? members = null)
    {
        var inMesh = members?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expiry = TimeSpan.FromSeconds(Math.Max(1, expirySeconds));
        return [.. rows.Values
            .Where(r => !r.Deleted && r.Key.StartsWith(MeshUiKeys.Presence, StringComparison.Ordinal))
            .Select(r => Parse(r.Key[MeshUiKeys.Presence.Length..], r.Value))
            .OfType<Entry>()
            .Where(e => !string.Equals(e.Machine, self, StringComparison.OrdinalIgnoreCase) && (inMesh is null || inMesh.Contains(e.Machine))
                && now.ToUniversalTime() - e.At < expiry)
            .OrderBy(e => e.Machine, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The machines that have each CLI on screen, by session id, in machine order.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Viewers(IEnumerable<Entry> entries) =>
        entries.SelectMany(e => e.Shown.Distinct(StringComparer.Ordinal).Select(s => (Session: s, e.Machine))).GroupBy(p => p.Session, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(p => p.Machine).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)], StringComparer.Ordinal);

    /// <summary>Whether input last came at <paramref name="lastInput"/> more than <paramref name="idleMinutes"/> before <paramref name="now"/>.</summary>
    public static bool Idle(DateTime lastInput, DateTime now, int idleMinutes) => now - lastInput >= TimeSpan.FromMinutes(Math.Max(1, idleMinutes));

    /// <summary>
    /// Writes one machine's <c>presence/{machine}</c> row through a replica: on a change of what it shows, again once a third of
    /// the expiry has passed, and a tombstone once it shows nothing or is idle (only when a row of its stands).
    /// </summary>
    public sealed class Publisher(MeshUiReplica replica, string machine)
    {
        private readonly Lock gate = new();
        private string? focused;
        private string[] open = [];
        private string[] shownAll = [];
        private DateTime at = DateTime.MinValue;

        /// <summary>The key it writes.</summary>
        public string Key { get; } = MeshUiKeys.PresenceKey(machine);

        /// <summary>Publishes <paramref name="shown"/> on screen and <paramref name="opened"/> open as of <paramref name="now"/>, or
        /// clears when <paramref name="idle"/> or showing nothing; true when it wrote.</summary>
        public bool Publish(string? shown, IEnumerable<string> opened, bool idle, DateTime now, int expirySeconds, IEnumerable<string>? everyShown = null)
        {
            if (replica.KeptHere is { } kept)
            {
                (opened, everyShown) = ([.. opened.Where(kept.Session)], everyShown is null ? null : [.. everyShown.Where(kept.Session)]);
                if (!kept.Session(shown)) shown = null;
            }
            string[] list = [.. opened.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            string[] all = [.. (everyShown ?? (shown is null ? [] : [shown])).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            if (idle || (shown is null && list.Length == 0 && all.Length == 0)) return Clear();
            lock (gate)
            {
                var renewEvery = TimeSpan.FromSeconds(Math.Max(1, expirySeconds) / 3.0);
                if (replica.Value(Key) is not null && shown == focused && list.SequenceEqual(open) && all.SequenceEqual(shownAll) && now - at < renewEvery) return false;
                (focused, open, shownAll, at) = (shown, list, all, now);
            }
            replica.Edit(Key, Value(shown, list, now, all));
            return true;
        }

        /// <summary>Removes this machine's row (closing, leaving the mesh, idle); true when one stood.</summary>
        public bool Clear()
        {
            lock (gate)
            {
                (focused, open, shownAll, at) = (null, [], [], DateTime.MinValue);
                if (replica.Value(Key) is null) return false;
            }
            replica.Edit(Key, null);
            return true;
        }
    }
}
