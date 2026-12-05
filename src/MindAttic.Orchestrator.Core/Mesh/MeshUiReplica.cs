using System.Data.Common;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// This process's copy of the shared UI state (docs/MESH_ARCHITECTURE.md j, M.ORCH-T3020): every row of one scope, the restore
/// epoch they belong to and the watermark (the highest revision caught up to without a gap), in memory and in the local
/// orchestrator.db <c>state</c> row <see cref="StateName"/>, so a restart starts from the last known state and then catches up
/// with <see cref="CatchUp"/>. A batch from another epoch, or a snapshot, replaces the rows; a delta merges by
/// <see cref="MeshUiState.Apply(IDictionary{string, MeshUiState.Row}, MeshUiState.Row)"/>, so a row only ever moves to a higher
/// revision. A pushed row merges the same way but leaves the watermark alone, since rows below it may not have arrived yet.
/// <see cref="Changed"/> is raised once per key whose row changed, after the lock is released. A row whose key is outside
/// <see cref="MeshUiKeys"/> is refused wherever it comes from: the store, a push or the kept copy (M.ORCH-T3027).
/// </summary>
public sealed class MeshUiReplica
{
    /// <summary>The <c>state</c> row the replica is kept in.</summary>
    public const string StateName = "mesh-ui";

    /// <summary>What is kept: the epoch, the watermark and the rows.</summary>
    public sealed class Saved
    {
        public string Scope { get; set; } = MeshUiState.OwnerScope;
        public long Epoch { get; set; }
        public long Watermark { get; set; }
        public List<MeshUiState.Row> Rows { get; set; } = [];
    }

    /// <summary>One key whose row changed: what it held before (null: nothing) and what it holds now (null: dropped by a snapshot).</summary>
    public sealed record Change(string Key, MeshUiState.Row? Old, MeshUiState.Row? New);

    private readonly object gate = new();
    private readonly JsonStore? store;
    private readonly Dictionary<string, MeshUiState.Row> rows = new(StringComparer.Ordinal);
    private long epoch;
    private long watermark;
    private bool caughtUp;

    /// <summary>Raised once per key whose row changed, on the thread that applied it.</summary>
    public event EventHandler<Change>? Changed;

    public string Scope { get; }

    /// <summary>Starts from what <paramref name="store"/> keeps for <paramref name="scope"/> (nothing when it keeps none, keeps another
    /// scope's, or can't be read now); a null store keeps nothing.</summary>
    public MeshUiReplica(JsonStore? store, string scope = MeshUiState.OwnerScope)
    {
        this.store = store;
        Scope = scope;
        if (store is null) return;
        try
        {
            if (store.TryLoad<Saved>(StateName, out var saved) && saved.Scope == scope)
            {
                (epoch, watermark) = (saved.Epoch, saved.Watermark);
                foreach (var row in saved.Rows.Where(Shared)) MeshUiState.Apply(rows, row);
                caughtUp = saved.Watermark > 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { }
    }

    public long Epoch { get { lock (gate) return epoch; } }

    public long Watermark { get { lock (gate) return watermark; } }

    /// <summary>A copy of every row held, tombstones included.</summary>
    public IReadOnlyDictionary<string, MeshUiState.Row> Rows { get { lock (gate) return new Dictionary<string, MeshUiState.Row>(rows, StringComparer.Ordinal); } }

    /// <summary><paramref name="key"/>'s row, tombstone included; null when none is held.</summary>
    public MeshUiState.Row? Get(string key) { lock (gate) return rows.GetValueOrDefault(key); }

    /// <summary><paramref name="key"/>'s JSON value; null when it has none or was deleted.</summary>
    public string? Value(string key) => Get(key) is { Deleted: false } row ? row.Value : null;

    /// <summary>Reads what is newer than the watermark from <paramref name="state"/> (a whole snapshot when the store's epoch moved or
    /// nothing has been read yet) and applies it. Throws what <see cref="MeshUiState.Since"/> throws.</summary>
    public IReadOnlyList<Change> CatchUp(MeshUiState state)
    {
        long fromEpoch, fromWatermark;
        lock (gate) (fromEpoch, fromWatermark) = (epoch, caughtUp ? watermark : 0);
        return Apply(state.Since(fromEpoch, fromWatermark, Scope));
    }

    /// <summary>Applies <paramref name="batch"/>: a snapshot or another epoch replaces every row, a delta keeps each row whose
    /// revision is higher; the watermark moves to the batch's end (never back, within one epoch). Keeps and announces the result.</summary>
    public IReadOnlyList<Change> Apply(MeshUiState.Batch batch)
    {
        var changes = new List<Change>();
        lock (gate)
        {
            if (batch.IsSnapshot || batch.Epoch != epoch)
            {
                var next = new Dictionary<string, MeshUiState.Row>(StringComparer.Ordinal);
                foreach (var row in batch.Rows.Where(Shared)) MeshUiState.Apply(next, row);
                foreach (var (key, old) in rows)
                    if (!next.TryGetValue(key, out var now)) changes.Add(new(key, old, null));
                    else if (old.Value != now.Value || old.Deleted != now.Deleted) changes.Add(new(key, old, now));
                foreach (var (key, now) in next)
                    if (!rows.ContainsKey(key)) changes.Add(new(key, null, now));
                rows.Clear();
                foreach (var (key, row) in next) rows[key] = row;
                (epoch, watermark) = (batch.Epoch, batch.To);
            }
            else
            {
                Merge(batch.Rows, changes);
                watermark = Math.Max(watermark, batch.To);
            }
            caughtUp = true;
            Keep();
        }
        Raise(changes);
        return changes;
    }

    /// <summary>Applies one pushed row when it is newer than the one held; the watermark stays where it is.</summary>
    public IReadOnlyList<Change> Apply(MeshUiState.Row row)
    {
        var changes = new List<Change>();
        lock (gate)
        {
            Merge([row], changes);
            if (changes.Count > 0) Keep();
        }
        Raise(changes);
        return changes;
    }

    private void Merge(IEnumerable<MeshUiState.Row> incoming, List<Change> changes)
    {
        var before = new Dictionary<string, MeshUiState.Row?>(StringComparer.Ordinal);
        foreach (var row in incoming.Where(r => r.Scope == Scope && Shared(r)))
        {
            var old = rows.GetValueOrDefault(row.Key);
            if (!MeshUiState.Apply(rows, row)) continue;
            before.TryAdd(row.Key, old);
        }
        foreach (var (key, old) in before) changes.Add(new(key, old, rows[key]));
    }

    private static bool Shared(MeshUiState.Row row) => MeshUiKeys.IsShared(row.Key);

    private void Keep()
    {
        if (store is null) return;
        try { store.Save(StateName, new Saved { Scope = Scope, Epoch = epoch, Watermark = watermark, Rows = [.. rows.Values.OrderBy(r => r.Rev)] }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException) { }
    }

    private void Raise(List<Change> changes)
    {
        foreach (var change in changes) Changed?.Invoke(this, change);
    }
}
