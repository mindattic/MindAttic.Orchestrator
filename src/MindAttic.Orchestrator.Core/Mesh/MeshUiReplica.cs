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
/// A local <see cref="Edit"/> shows at once, pending with its op id, and waits in the kept outbox until <see cref="Flush(MeshUiState, OrchestratorSettings, string?)"/>
/// gets the store's answer, retrying with jittered backoff (M.ORCH-T3023). While a key is pending, rows arriving for it still
/// merge underneath but are not shown, so the value never flicks back; the store's answer then shows whichever row is newer.
/// </summary>
public sealed class MeshUiReplica
{
    /// <summary>The <c>state</c> row the replica is kept in.</summary>
    public const string StateName = "mesh-ui";

    /// <summary>What is kept: the epoch, the watermark, the rows and the outbox of edits the store hasn't answered.</summary>
    public sealed class Saved
    {
        public string Scope { get; set; } = MeshUiState.OwnerScope;
        public long Epoch { get; set; }
        public long Watermark { get; set; }
        public List<MeshUiState.Row> Rows { get; set; } = [];
        public List<Op> Outbox { get; set; } = [];
    }

    /// <summary>One key whose row changed: what it held before (null: nothing) and what it holds now (null: dropped by a snapshot).</summary>
    public sealed record Change(string Key, MeshUiState.Row? Old, MeshUiState.Row? New);

    /// <summary>A local edit waiting for the store: its op id, key and value (null when <see cref="Deleted"/>), the revision held for
    /// the key when it was made (the base of an <c>if-unchanged</c> replay), when it was made, how many sends failed and when the
    /// next is due.</summary>
    public sealed record Op(Guid OpId, string Key, string? Value, bool Deleted, long BaseRev, DateTime At, int Attempts, DateTime NextAt);

    private readonly object gate = new();
    private readonly JsonStore? store;
    private readonly Dictionary<string, MeshUiState.Row> rows = new(StringComparer.Ordinal);
    private readonly List<Op> outbox = [];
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
                outbox.AddRange((saved.Outbox ?? []).Where(o => MeshUiKeys.IsShared(o.Key)));
                caughtUp = saved.Watermark > 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { }
    }

    public long Epoch { get { lock (gate) return epoch; } }

    public long Watermark { get { lock (gate) return watermark; } }

    /// <summary>A copy of every row shown, tombstones and pending edits included.</summary>
    public IReadOnlyDictionary<string, MeshUiState.Row> Rows
    {
        get
        {
            lock (gate)
            {
                var shown = new Dictionary<string, MeshUiState.Row>(rows, StringComparer.Ordinal);
                foreach (var op in outbox) shown[op.Key] = PendingRow(op);
                return shown;
            }
        }
    }

    /// <summary>A copy of the edits the store hasn't answered yet, oldest first.</summary>
    public IReadOnlyList<Op> Outbox { get { lock (gate) return [.. outbox]; } }

    /// <summary><paramref name="key"/>'s row as shown (a pending edit's while one waits), tombstone included; null when none is held.</summary>
    public MeshUiState.Row? Get(string key) { lock (gate) return Shown(key); }

    /// <summary><paramref name="key"/>'s JSON value; null when it has none or was deleted.</summary>
    public string? Value(string key) => Get(key) is { Deleted: false } row ? row.Value : null;

    /// <summary>The edit waiting for the store on <paramref name="key"/>; null when none is.</summary>
    public Op? Pending(string key) { lock (gate) return outbox.Find(o => o.Key == key); }

    /// <summary>Shows <paramref name="value"/> (JSON; null deletes) as <paramref name="key"/>'s at once, pending under a new op id, and
    /// queues it for the store, replacing an edit of the same key still waiting. Throws <see cref="ArgumentException"/> for a key
    /// outside <see cref="MeshUiKeys"/>.</summary>
    public Op Edit(string key, string? value)
    {
        MeshUiKeys.Require(key);
        var now = DateTime.UtcNow;
        Op op;
        Change change;
        lock (gate)
        {
            var old = Shown(key);
            op = new(Guid.NewGuid(), key, value, value is null, rows.GetValueOrDefault(key)?.Rev ?? 0, now, 0, now);
            outbox.RemoveAll(o => o.Key == key);
            outbox.Add(op);
            change = new(key, old, PendingRow(op));
            Keep();
        }
        Raise([change]);
        return op;
    }

    /// <summary>Sends every due edit through <paramref name="state"/> (last writer wins), backing off by
    /// <see cref="OrchestratorSettings.MeshUiOutboxBackoffMs"/> up to <see cref="OrchestratorSettings.MeshUiOutboxBackoffMaxMs"/>.</summary>
    public int Flush(MeshUiState state, OrchestratorSettings settings, string? byUser = null) =>
        Flush(op => op.Deleted ? state.Delete(op.Key, op.OpId, byUser, Scope) : state.Set(op.Key, op.Value!, op.OpId, byUser, Scope),
            settings.MeshUiOutboxBackoffMs, settings.MeshUiOutboxBackoffMaxMs);

    /// <summary>Sends every edit due by <paramref name="now"/> through <paramref name="send"/>, oldest first, and applies each answer:
    /// the pending mark clears and the key shows the newer of its edit and the row the store holds. A send the store can't take
    /// stops the pass and puts every edit still due back by <see cref="Backoff"/>. Answers how many edits the store answered.</summary>
    public int Flush(Func<Op, MeshUiState.Result> send, int backoffMs, int backoffMaxMs, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        List<Op> due;
        lock (gate) due = [.. outbox.Where(o => o.NextAt <= at)];
        var answered = 0;
        foreach (var op in due)
        {
            MeshUiState.Result result;
            try { result = send(op); }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or IOException)
            {
                Retry(due.Skip(answered), at, backoffMs, backoffMaxMs);
                break;
            }
            Acknowledge(op, result);
            answered++;
        }
        return answered;
    }

    /// <summary>The wait before retry number <paramref name="attempts"/>: <paramref name="baseMs"/> doubled per earlier failure, at most
    /// <paramref name="maxMs"/>, of which the upper half is scaled by <paramref name="jitter"/> (0 to 1) so nodes don't retry together.</summary>
    public static TimeSpan Backoff(int attempts, int baseMs, int maxMs, double jitter)
    {
        var ceiling = Math.Min(Math.Max(1, maxMs), Math.Max(1, baseMs) * Math.Pow(2, Math.Clamp(attempts - 1, 0, 30)));
        return TimeSpan.FromMilliseconds(ceiling / 2 * (1 + Math.Clamp(jitter, 0, 1)));
    }

    private void Retry(IEnumerable<Op> failed, DateTime at, int backoffMs, int backoffMaxMs)
    {
        lock (gate)
        {
            foreach (var op in failed)
            {
                var i = outbox.FindIndex(o => o.OpId == op.OpId);
                if (i < 0) continue;
                var attempts = outbox[i].Attempts + 1;
                outbox[i] = outbox[i] with { Attempts = attempts, NextAt = at + Backoff(attempts, backoffMs, backoffMaxMs, Random.Shared.NextDouble()) };
            }
            Keep();
        }
    }

    private void Acknowledge(Op op, MeshUiState.Result result)
    {
        var changes = new List<Change>();
        lock (gate)
        {
            var old = Shown(op.Key);
            outbox.RemoveAll(o => o.OpId == op.OpId);
            if (result.Current is { } current && current.Scope == Scope && current.Key == op.Key) MeshUiState.Apply(rows, current);
            var now = Shown(op.Key);
            if (!Equals(old, now)) changes.Add(new(op.Key, old, now));
            Keep();
        }
        Raise(changes);
    }

    /// <summary>Reads what is newer than the watermark from <paramref name="state"/> (a whole snapshot when the store's epoch moved or
    /// nothing has been read yet) and applies it. Throws what <see cref="MeshUiState.Since"/> throws.</summary>
    public IReadOnlyList<Change> CatchUp(MeshUiState state)
    {
        long fromEpoch, fromWatermark;
        lock (gate) (fromEpoch, fromWatermark) = (epoch, caughtUp ? watermark : 0);
        return Apply(state.Since(fromEpoch, fromWatermark, Scope));
    }

    /// <summary>Applies <paramref name="batch"/>: a snapshot or another epoch replaces every row, a delta keeps each row whose
    /// revision is higher; the watermark moves to the batch's end (never back, within one epoch). Keeps and announces the result;
    /// a pending key's row is replaced underneath without being announced.</summary>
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
                    if (IsPending(key)) continue;
                    else if (!next.TryGetValue(key, out var now)) changes.Add(new(key, old, null));
                    else if (old.Value != now.Value || old.Deleted != now.Deleted) changes.Add(new(key, old, now));
                foreach (var (key, now) in next)
                    if (!rows.ContainsKey(key) && !IsPending(key)) changes.Add(new(key, null, now));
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
            if (Merge([row], changes)) Keep();
        Raise(changes);
        return changes;
    }

    private bool Merge(IEnumerable<MeshUiState.Row> incoming, List<Change> changes)
    {
        var before = new Dictionary<string, MeshUiState.Row?>(StringComparer.Ordinal);
        foreach (var row in incoming.Where(r => r.Scope == Scope && Shared(r)))
        {
            var old = rows.GetValueOrDefault(row.Key);
            if (!MeshUiState.Apply(rows, row)) continue;
            before.TryAdd(row.Key, old);
        }
        foreach (var (key, old) in before)
            if (!IsPending(key)) changes.Add(new(key, old, rows[key]));
        return before.Count > 0;
    }

    private bool IsPending(string key) => outbox.Exists(o => o.Key == key);

    private MeshUiState.Row? Shown(string key) => outbox.Find(o => o.Key == key) is { } op ? PendingRow(op) : rows.GetValueOrDefault(key);

    private MeshUiState.Row PendingRow(Op op) => new(Scope, op.Key, op.Deleted ? null : op.Value, op.Deleted, op.BaseRev, op.OpId, "", null, op.At);

    private static bool Shared(MeshUiState.Row row) => MeshUiKeys.IsShared(row.Key);

    private void Keep()
    {
        if (store is null) return;
        try { store.Save(StateName, new Saved { Scope = Scope, Epoch = epoch, Watermark = watermark, Rows = [.. rows.Values.OrderBy(r => r.Rev)], Outbox = [.. outbox] }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException) { }
    }

    private void Raise(List<Change> changes)
    {
        foreach (var change in changes) Changed?.Invoke(this, change);
    }
}
