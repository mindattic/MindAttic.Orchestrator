using System.Data.Common;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Mesh;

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
/// After an outage or an epoch change the outbox replays <c>if-unchanged</c> against each edit's <see cref="Op.BaseRev"/>; an edit
/// the store refuses raises <see cref="NotApplied"/> with the row that stands, and <see cref="Offline"/> says the store can't be
/// reached (M.ORCH-T3024). An incoming row from another write that overwrites a field whose edit the store answered within
/// <see cref="LostEditWindow"/> raises <see cref="Overwritten"/> with the machine that changed it, so a hot key fight shows (M.ORCH-T3026).
/// Every process on the machine (daemon, dashboard, CLI) keeps its replica in the same row, so a save never replaces it: it reads
/// the row in one write transaction and merges, rows by revision and the outbox by op id, taking in the other processes' pending
/// edits and keeping its own; an edit leaves the row only once a process got the store's answer for it or replaced it with a newer
/// edit of its key (M.ORCH-T3043). <see cref="Sync"/> takes in what the others kept without anything of its own to save.
/// Edits made without the store arrive from mesh peers as <see cref="PeerEdit"/>s (M.ORCH-T3803): of two for a key the higher HLC
/// wins, and one shows over the store's row until the store numbers a revision above the one it was made on; they are kept with the
/// rows and dropped with them when the epoch changes.
/// On a member's own machine (<see cref="KeptNode"/>, M.ORCH-T5006) an edit <see cref="KeptNode.Shares"/> doesn't let out never enters
/// the outbox: it is kept and shown here alone, over whatever the store holds for the key, and is in no <see cref="Dump"/>.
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
        public List<PeerEdit> Peer { get; set; } = [];

        /// <summary>The edits a kept node keeps to itself (M.ORCH-T5006); never sent anywhere.</summary>
        public List<Op> Own { get; set; } = [];
    }

    /// <summary>One key whose row changed: what it held before (null: nothing) and what it holds now (null: dropped by a snapshot).</summary>
    public sealed record Change(string Key, MeshUiState.Row? Old, MeshUiState.Row? New);

    /// <summary>A local edit waiting for the store: its op id, key and value (null when <see cref="Deleted"/>), the revision held for
    /// the key when it was made (the base of an <c>if-unchanged</c> replay), when it was made, how many sends failed and when the
    /// next is due; <see cref="Replay"/> when it waited through an outage or an epoch change, so it goes out <c>if-unchanged</c>.</summary>
    public sealed record Op(Guid OpId, string Key, string? Value, bool Deleted, long BaseRev, DateTime At, int Attempts, DateTime NextAt, bool Replay = false);

    /// <summary>A replayed edit the store refused because another node changed <see cref="Op.Key"/> meanwhile; <see cref="Current"/>
    /// is the row that stands.</summary>
    public sealed record Refusal(Op Op, MeshUiState.Row Current)
    {
        /// <summary>"not applied: changed on laptop at 21:14", in this machine's time.</summary>
        public string Text => NotAppliedText(Current);
    }

    /// <summary>What the user is told when <paramref name="current"/> stood against a replayed edit: the machine and time that changed it.</summary>
    public static string NotAppliedText(MeshUiState.Row current)
    {
        var at = current.SetAt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(current.SetAt, DateTimeKind.Utc) : current.SetAt;
        var machine = string.IsNullOrWhiteSpace(current.SetBy) ? "another machine" : current.SetBy;
        return $"not applied: changed on {machine} at {at.ToLocalTime():HH:mm}";
    }

    /// <summary>A field this replica wrote moments before (<see cref="Mine"/>, the store's row for its own op) that an incoming row from
    /// another write (<see cref="Theirs"/>) has just overwritten: the loser of a hot key fight (docs/research/MESH_UI_SYNC.md 3.3 and 6,
    /// M.ORCH-T3026). The losing op stays in <c>mesh_ui_ops_seen</c>; <see cref="Theirs"/> carries the machine the trigger stamped.</summary>
    public sealed record LostEdit(string Key, MeshUiState.Row Mine, MeshUiState.Row Theirs)
    {
        /// <summary>"changed on laptop at 21:14", in this machine's time.</summary>
        public string Text => ChangedByText(Theirs);
    }

    /// <summary>What the user is told when <paramref name="theirs"/> overwrote a field this machine had just set: the machine and time.</summary>
    public static string ChangedByText(MeshUiState.Row theirs)
    {
        var at = theirs.SetAt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(theirs.SetAt, DateTimeKind.Utc) : theirs.SetAt;
        var machine = string.IsNullOrWhiteSpace(theirs.SetBy) ? "another machine" : theirs.SetBy;
        return $"changed on {machine} at {at.ToLocalTime():HH:mm}";
    }

    /// <summary>How long after the store answers one of this replica's edits an incoming row overwriting it counts as a
    /// <see cref="LostEdit"/> ("moments before"); later overwrites are ordinary changes.</summary>
    public TimeSpan LostEditWindow { get; set; } = TimeSpan.FromSeconds(60);

    private readonly object gate = new();
    private readonly JsonStore? store;
    private readonly Dictionary<string, (Guid OpId, DateTime At)> acked = new(StringComparer.Ordinal);
    private readonly List<LostEdit> lost = [];
    private readonly List<MeshUiState.Row> took = [];
    private readonly Dictionary<string, MeshUiState.Row> rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PeerEdit>> peer = new(StringComparer.Ordinal);
    private readonly List<Op> outbox = [];
    private readonly List<Op> own = [];
    private readonly HashSet<Guid> unsaved = [];
    private readonly HashSet<Guid> dropped = [];
    private long epoch;
    private long watermark;
    private bool caughtUp;
    private bool offline;
    private bool replaced;

    /// <summary>Raised once per key whose row changed, on the thread that applied it.</summary>
    public event EventHandler<Change>? Changed;

    /// <summary>Raised with the rows the store numbered that this replica took in (pushed, caught up, kept by another process or the
    /// store's answer to an edit), whether or not they changed what is shown (a peer or pending edit can stand over them), on the
    /// thread that applied them, after <see cref="Changed"/> (M.ORCH-T4007).</summary>
    public event EventHandler<IReadOnlyList<MeshUiState.Row>>? Took;

    /// <summary>Raised when a replayed edit is refused, on the thread that flushed it.</summary>
    public event EventHandler<Refusal>? NotApplied;

    /// <summary>Raised when an incoming row overwrites a field this replica set within <see cref="LostEditWindow"/>, on the thread
    /// that applied it, after <see cref="Changed"/>.</summary>
    public event EventHandler<LostEdit>? Overwritten;

    /// <summary>Raised with the new <see cref="Offline"/> whenever it flips, on the thread that found out.</summary>
    public event EventHandler<bool>? OfflineChanged;

    public string Scope { get; }

    /// <summary>What this machine may send when it is a member's own, asked at each edit and send; null on the owner's.</summary>
    internal Func<KeptNode?> Kept { get; init; } = KeptNode.Here;

    /// <summary><see cref="Kept"/> as it is now.</summary>
    internal KeptNode? KeptHere => Kept();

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
                foreach (var edit in saved.Peer ?? []) MergePeer(edit);
                own.AddRange((saved.Own ?? []).Where(o => MeshUiKeys.IsShared(o.Key)));
                caughtUp = saved.Watermark > 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { }
    }

    public long Epoch { get { lock (gate) return epoch; } }

    public long Watermark { get { lock (gate) return watermark; } }

    /// <summary>Whether the store couldn't be reached by the last send or catch-up: edits queue and replay once it answers.</summary>
    public bool Offline { get { lock (gate) return offline; } }

    /// <summary>A copy of every row shown, tombstones and pending edits included.</summary>
    public IReadOnlyDictionary<string, MeshUiState.Row> Rows
    {
        get
        {
            lock (gate)
            {
                var shown = new Dictionary<string, MeshUiState.Row>(rows, StringComparer.Ordinal);
                foreach (var key in peer.Keys) if (Winner(key) is { } edit) shown[key] = PeerRow(edit);
                foreach (var op in outbox) shown[op.Key] = PendingRow(op);
                foreach (var op in own) shown[op.Key] = PendingRow(op);
                return shown;
            }
        }
    }

    /// <summary>What this replica holds (M.ORCH-T3042): its scope, epoch, watermark, the rows the store answered (pending edits not laid
    /// over them, tombstones included) by revision, and the outbox.</summary>
    public UiDump Dump()
    {
        lock (gate) return new(Scope, epoch, watermark, [.. rows.Values.OrderBy(r => r.Rev)], [.. outbox]);
    }

    /// <summary>A copy of the edits the store hasn't answered yet, oldest first.</summary>
    public IReadOnlyList<Op> Outbox { get { lock (gate) return [.. outbox]; } }

    /// <summary><paramref name="key"/>'s row as shown (a pending edit's while one waits), tombstone included; null when none is held.</summary>
    public MeshUiState.Row? Get(string key) { lock (gate) return Shown(key); }

    /// <summary><paramref name="key"/>'s JSON value; null when it has none or was deleted.</summary>
    public string? Value(string key) => Get(key) is { Deleted: false } row ? row.Value : null;

    /// <summary>The peer's edit standing over the store's row for <paramref name="key"/>; null when none does.</summary>
    public PeerEdit? Peer(string key) { lock (gate) return Winner(key); }

    /// <summary>A copy of every peer edit held that the store hasn't passed, the ones shown and the ones kept in case they come to
    /// be (M.ORCH-T3916).</summary>
    public IReadOnlyList<PeerEdit> PeerEdits { get { lock (gate) return [.. HeldEdits()]; } }

    /// <summary>Takes in <paramref name="edit"/>, made without the store, unless the store holds a revision above its base or a held
    /// edit makes it moot (one with a base as high and an HLC as high); answers whether it was taken. Per key the edit shown is the
    /// one with the highest HLC among those the store hasn't passed, so a node shows the same whatever order the rows and edits came
    /// in (M.ORCH-T3916). Announces the key when it now shows differently.</summary>
    public bool Apply(PeerEdit edit)
    {
        var changes = new List<Change>();
        lock (gate)
        {
            var old = Shown(edit.Key);
            if (!MergePeer(edit)) return false;
            if (Shown(edit.Key) is var now && !Equals(old, now)) changes.Add(new(edit.Key, old, now));
            Keep();
        }
        Raise(changes);
        return true;
    }

    private bool MergePeer(PeerEdit edit)
    {
        if (!MeshUiKeys.IsShared(edit.Key) || !Stands(edit)) return false;
        if (!peer.TryGetValue(edit.Key, out var held)) peer[edit.Key] = held = [];
        held.RemoveAll(e => !Stands(e));
        if (held.Exists(e => Covers(e, edit))) return false;
        held.RemoveAll(e => Covers(edit, e));
        held.Add(edit);
        return true;
    }

    /// <summary>Whether <paramref name="a"/> makes <paramref name="b"/> moot: whenever the store leaves <paramref name="b"/> standing it
    /// leaves <paramref name="a"/> too, and <paramref name="a"/>'s HLC is as high.</summary>
    private static bool Covers(PeerEdit a, PeerEdit b) => a.BaseRev >= b.BaseRev && a.Hlc.CompareTo(b.Hlc) >= 0;

    /// <summary>The edit shown for <paramref name="key"/>: the highest HLC among the held edits the store hasn't passed.</summary>
    private PeerEdit? Winner(string key) => peer.TryGetValue(key, out var held) ? held.Where(Stands).MaxBy(e => e.Hlc) : null;

    private IEnumerable<PeerEdit> HeldEdits() => peer.Values.SelectMany(h => h).Where(Stands);

    private bool Stands(PeerEdit edit) => edit.BaseRev >= (rows.GetValueOrDefault(edit.Key)?.Rev ?? 0);

    /// <summary>The edit waiting for the store on <paramref name="key"/>; null when none is.</summary>
    public Op? Pending(string key) { lock (gate) return outbox.Find(o => o.Key == key); }

    /// <summary>Shows <paramref name="value"/> (JSON; null deletes) as <paramref name="key"/>'s at once, pending under a new op id, and
    /// queues it for the store, replacing an edit of the same key still waiting. Throws <see cref="ArgumentException"/> for a key
    /// outside <see cref="MeshUiKeys"/>. On a kept node an edit that may not leave it is only kept here (M.ORCH-T5006); a delete
    /// leaves it only when there is a shared value to delete.</summary>
    public Op Edit(string key, string? value)
    {
        MeshUiKeys.Require(key);
        var now = DateTime.UtcNow;
        if (Kept() is { } kept && !(value is null ? HasShared(key) : kept.Shares(key, value))) return KeepHere(key, value, now);
        Op op;
        Change change;
        lock (gate)
        {
            var old = Shown(key);
            op = new(Guid.NewGuid(), key, value, value is null, rows.GetValueOrDefault(key)?.Rev ?? 0, now, 0, now, offline);
            foreach (var superseded in outbox.Where(o => o.Key == key)) Drop(superseded.OpId);
            outbox.RemoveAll(o => o.Key == key);
            DropOwn(key);
            outbox.Add(op);
            unsaved.Add(op.OpId);
            change = new(key, old, PendingRow(op));
            Keep();
        }
        Raise([change]);
        return op;
    }

    /// <summary>Whether <paramref name="key"/> has a value outside this machine, or one on its way there.</summary>
    private bool HasShared(string key)
    {
        lock (gate)
            return outbox.Exists(o => o.Key == key) || Winner(key) is { Value: not null } || rows.GetValueOrDefault(key) is { Deleted: false };
    }

    /// <summary>An edit that stays on this machine: kept in <see cref="Saved.Own"/> (a delete just drops the one held). A setting is
    /// already in this machine's own settings, so nothing is kept over the mesh's later value of it.</summary>
    private Op KeepHere(string key, string? value, DateTime now)
    {
        var op = new Op(Guid.NewGuid(), key, value, value is null, 0, now, 0, now);
        if (key.StartsWith(MeshUiKeys.Setting, StringComparison.Ordinal)) return op;
        var changes = new List<Change>();
        lock (gate)
        {
            var old = Shown(key);
            foreach (var superseded in outbox.Where(o => o.Key == key)) Drop(superseded.OpId);
            outbox.RemoveAll(o => o.Key == key);
            DropOwn(key);
            if (value is not null)
            {
                own.Add(op);
                unsaved.Add(op.OpId);
            }
            if (Shown(key) is var shown && !Equals(old, shown)) changes.Add(new(key, old, shown));
            Keep();
        }
        Raise(changes);
        return op;
    }

    private void DropOwn(string key)
    {
        foreach (var held in own.Where(o => o.Key == key)) Drop(held.OpId);
        own.RemoveAll(o => o.Key == key);
    }

    /// <summary>On a kept node, takes out of the outbox each edit that may no longer leave it (its CLI ended or moved to another repo
    /// before the edit was sent) and keeps it here alone. Called before every send.</summary>
    internal void Withhold()
    {
        if (Kept() is not { } kept) return;
        var held = Outbox.Where(o => !o.Deleted && !kept.Shares(o.Key, o.Value)).Select(o => o.OpId).ToHashSet();
        if (held.Count == 0) return;
        lock (gate)
        {
            foreach (var op in outbox.Where(o => held.Contains(o.OpId)).ToList())
            {
                outbox.Remove(op);
                Drop(op.OpId);
                if (op.Key.StartsWith(MeshUiKeys.Setting, StringComparison.Ordinal)) continue;
                DropOwn(op.Key);
                var mine = op with { OpId = Guid.NewGuid() };
                own.Add(mine);
                unsaved.Add(mine.OpId);
            }
            Keep();
        }
        Raise([]);
    }

    /// <summary>Takes edit <paramref name="opId"/> out of the outbox without the store's answer (M.ORCH-T3913): with
    /// <c>replica.sync = peer</c> it went to the peers as a <see cref="PeerEdit"/> instead. Announces the key when it now shows
    /// differently.</summary>
    public void Settle(Guid opId)
    {
        var changes = new List<Change>();
        lock (gate)
        {
            if (outbox.Find(o => o.OpId == opId) is not { } op) return;
            var old = Shown(op.Key);
            outbox.RemoveAll(o => o.OpId == opId);
            Drop(opId);
            if (Shown(op.Key) is var now && !Equals(old, now)) changes.Add(new(op.Key, old, now));
            Keep();
        }
        Raise(changes);
    }

    /// <summary>Sends every due edit through <paramref name="state"/>, last writer wins, or <c>if-unchanged</c> for a <see cref="Op.Replay"/>,
    /// backing off by <see cref="OrchestratorSettings.MeshUiOutboxBackoffMs"/> up to <see cref="OrchestratorSettings.MeshUiOutboxBackoffMaxMs"/>.</summary>
    public int Flush(MeshUiState state, OrchestratorSettings settings, string? byUser = null) =>
        Flush(op => op.Replay ? state.SetIfUnchanged(op.Key, op.Deleted ? null : op.Value, op.BaseRev, op.OpId, byUser, Scope)
                : op.Deleted ? state.Delete(op.Key, op.OpId, byUser, Scope) : state.Set(op.Key, op.Value!, op.OpId, byUser, Scope),
            settings.MeshUiOutboxBackoffMs, settings.MeshUiOutboxBackoffMaxMs, storeEpoch: state.Epoch);

    /// <summary>Sends every edit due by <paramref name="now"/> through <paramref name="send"/>, oldest first, and applies each answer:
    /// the pending mark clears and the key shows the newer of its edit and the row the store holds; a refused replay raises
    /// <see cref="NotApplied"/>. Before sending a live edit it reads <paramref name="storeEpoch"/>, when given, and an epoch other
    /// than the replica's marks the whole outbox for replay. A send the store can't take stops the pass, puts every edit still due
    /// back by <see cref="Backoff"/> and turns <see cref="Offline"/> on; one it answers turns it off. Answers how many edits the
    /// store answered.</summary>
    public int Flush(Func<Op, MeshUiState.Result> send, int backoffMs, int backoffMaxMs, DateTime? now = null, Func<long>? storeEpoch = null)
    {
        Sync();
        Withhold();
        var at = now ?? DateTime.UtcNow;
        List<Op> due;
        bool live;
        lock (gate)
        {
            due = [.. outbox.Where(o => o.NextAt <= at)];
            live = caughtUp && due.Exists(o => !o.Replay);
        }
        if (due.Count == 0) return 0;
        try
        {
            if (live && storeEpoch is not null && storeEpoch() is var current && current != Epoch) MarkReplay();
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or IOException)
        {
            Retry(due, at, backoffMs, backoffMaxMs);
            return 0;
        }
        var answered = 0;
        for (var i = 0; i < due.Count; i++)
        {
            Op? op;
            lock (gate) op = outbox.Find(o => o.OpId == due[i].OpId);
            if (op is null) continue;
            MeshUiState.Result result;
            try { result = send(op); }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or IOException)
            {
                Retry(due.Skip(i), at, backoffMs, backoffMaxMs);
                break;
            }
            SetOffline(false);
            Acknowledge(op, result);
            answered++;
        }
        return answered;
    }

    /// <summary>Records whether the store could be reached, for a caller that read it some other way (a catch-up); going offline
    /// marks the outbox for replay.</summary>
    public void SetOffline(bool value)
    {
        lock (gate)
        {
            if (offline == value) return;
            offline = value;
            if (value) ReplayAll();
            Keep();
        }
        OfflineChanged?.Invoke(this, value);
    }

    private void MarkReplay()
    {
        lock (gate)
        {
            ReplayAll();
            Keep();
        }
    }

    private void ReplayAll()
    {
        for (var i = 0; i < outbox.Count; i++)
            if (!outbox[i].Replay) outbox[i] = outbox[i] with { Replay = true };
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
        SetOffline(true);
    }

    private void Acknowledge(Op op, MeshUiState.Result result)
    {
        var changes = new List<Change>();
        Refusal? refused = null;
        lock (gate)
        {
            var old = Shown(op.Key);
            if (result.Status == MeshUiState.Status.Conflict && result.Current is { } standing) refused = new(op, standing);
            outbox.RemoveAll(o => o.OpId == op.OpId);
            Drop(op.OpId);
            if (result.Current is { } current && current.Scope == Scope && current.Key == op.Key && MeshUiState.Apply(rows, current)) took.Add(current);
            if (result.Status != MeshUiState.Status.Conflict && rows.GetValueOrDefault(op.Key) is { } stands && stands.OpId == op.OpId)
                acked[op.Key] = (op.OpId, DateTime.UtcNow);
            var now = Shown(op.Key);
            if (!Equals(old, now)) changes.Add(new(op.Key, old, now));
            Keep();
        }
        Raise(changes);
        if (refused is not null) NotApplied?.Invoke(this, refused);
    }

    /// <summary>Reads what is newer than the watermark from <paramref name="state"/> (a whole snapshot when the store's epoch moved or
    /// nothing has been read yet) and applies it, turning <see cref="Offline"/> on when the store can't be read and off when it can.
    /// Throws what <see cref="MeshUiState.Since"/> throws.</summary>
    public IReadOnlyList<Change> CatchUp(MeshUiState state)
    {
        long fromEpoch, fromWatermark;
        lock (gate) (fromEpoch, fromWatermark) = (epoch, caughtUp ? watermark : 0);
        MeshUiState.Batch batch;
        try { batch = state.Since(fromEpoch, fromWatermark, Scope); }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or IOException)
        {
            SetOffline(true);
            throw;
        }
        SetOffline(false);
        return Apply(batch);
    }

    /// <summary>Applies <paramref name="batch"/>: a snapshot or another epoch replaces every row, a delta keeps each row whose
    /// revision is higher; the watermark moves to the batch's end (never back, within one epoch). Keeps and announces the result;
    /// a pending key's row is replaced underneath without being announced. Another epoch marks the outbox for replay.</summary>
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
                foreach (var (key, old) in rows)
                    if (next.TryGetValue(key, out var now)) NoteLost(key, old, now);
                if (caughtUp && batch.Epoch != epoch) ReplayAll();
                if (batch.Epoch != epoch) peer.Clear();
                took.AddRange(next.Values.Where(row => !Equals(rows.GetValueOrDefault(row.Key), row)));
                rows.Clear();
                foreach (var (key, row) in next) rows[key] = row;
                (epoch, watermark) = (batch.Epoch, batch.To);
                replaced = true;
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
            var shown = Shown(row.Key);
            if (!MeshUiState.Apply(rows, row)) continue;
            took.Add(row);
            NoteLost(row.Key, old, row);
            before.TryAdd(row.Key, shown);
        }
        foreach (var (key, old) in before)
            if (!IsPending(key) && Shown(key) is var now && !Equals(old, now)) changes.Add(new(key, old, now));
        return before.Count > 0;
    }

    /// <summary>Queues a <see cref="LostEdit"/> when <paramref name="now"/>, another op's row, replaced <paramref name="old"/>, the row of
    /// an edit of this replica the store answered within <see cref="LostEditWindow"/>, with a different value, while no newer edit of
    /// the key waits. Under the lock; <see cref="Raise"/> announces it.</summary>
    private void NoteLost(string key, MeshUiState.Row? old, MeshUiState.Row now)
    {
        if (old is null || !acked.TryGetValue(key, out var mine) || old.OpId != mine.OpId || now.OpId == mine.OpId) return;
        acked.Remove(key);
        if (IsPending(key) || DateTime.UtcNow - mine.At > LostEditWindow) return;
        if (old.Value == now.Value && old.Deleted == now.Deleted) return;
        lost.Add(new(key, old, now));
    }

    private bool IsPending(string key) => outbox.Exists(o => o.Key == key) || own.Exists(o => o.Key == key);

    private MeshUiState.Row? Shown(string key) =>
        own.Find(o => o.Key == key) is { } mine ? PendingRow(mine) :
        outbox.Find(o => o.Key == key) is { } op ? PendingRow(op)
        : Winner(key) is { } edit ? PeerRow(edit)
        : rows.GetValueOrDefault(key);

    private MeshUiState.Row PeerRow(PeerEdit edit) => new(Scope, edit.Key, edit.Value, edit.Value is null, edit.BaseRev, edit.OpId, edit.Writer, null, edit.At);

    private MeshUiState.Row PendingRow(Op op) => new(Scope, op.Key, op.Deleted ? null : op.Value, op.Deleted, op.BaseRev, op.OpId, "", null, op.At);

    private static bool Shared(MeshUiState.Row row) => MeshUiKeys.IsShared(row.Key);

    /// <summary>Takes in what the other processes on this machine kept in the row since this one last read it: their pending edits
    /// and rows newer than the ones held, without writing. Raises <see cref="Changed"/> for each key now shown differently.</summary>
    public IReadOnlyList<Change> Sync()
    {
        if (store is null) return [];
        var changes = new List<Change>();
        lock (gate)
        {
            var held = new Dictionary<string, MeshUiState.Row>(rows, StringComparer.Ordinal);
            var before = new Dictionary<string, MeshUiState.Row>(held, StringComparer.Ordinal);
            foreach (var op in outbox.Concat(own)) before[op.Key] = PendingRow(op);
            try
            {
                if (store.TryLoad<Saved>(StateName, out var saved) && saved.Scope == Scope) Absorb(saved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { }
            took.AddRange(rows.Values.Where(row => !Equals(held.GetValueOrDefault(row.Key), row)));
            var keys = new HashSet<string>(before.Keys, StringComparer.Ordinal);
            keys.UnionWith(rows.Keys);
            keys.UnionWith(outbox.Concat(own).Select(o => o.Key));
            foreach (var key in keys)
                if (before.GetValueOrDefault(key) is var old && Shown(key) is var now && !Equals(old, now)) changes.Add(new(key, old, now));
        }
        Raise(changes);
        return changes;
    }

    private static Op Later(Op held, Op kept) =>
        (kept.Attempts > held.Attempts ? kept : held) with { Replay = held.Replay || kept.Replay };

    private void Drop(Guid opId)
    {
        unsaved.Remove(opId);
        dropped.Add(opId);
    }

    /// <summary>Saves the replica merged with what the row holds now, in one write transaction, and takes the merge in; the rows
    /// another process kept that it takes in go to <see cref="Took"/> (M.ORCH-T4018).</summary>
    private void Keep()
    {
        if (store is null) return;
        var held = new Dictionary<string, MeshUiState.Row>(rows, StringComparer.Ordinal);
        Write(store);
        took.AddRange(rows.Values.Where(row => !Equals(held.GetValueOrDefault(row.Key), row)));
    }

    private void Write(JsonStore store)
    {
        // Read before the write transaction, and only when there is a tombstone it could drop.
        DateTime? cutoff = rows.Values.Any(IsToastTombstone)
            ? DateTime.UtcNow.AddDays(-Math.Max(1, store.LoadSettings().MeshUiTombstoneDays)) : null;
        try
        {
            // Every catch-up ends here, mostly with nothing new, and the row is large: written only when it differs (M.ORCH-T5569).
            store.UpdateIfChanged<Saved>(StateName, saved =>
            {
                if (saved.Scope == Scope) Absorb(saved);
                (saved.Scope, saved.Epoch, saved.Watermark) = (Scope, epoch, watermark);
                saved.Rows = [.. rows.Values.Where(r => !(IsToastTombstone(r) && r.SetAt < cutoff)).OrderBy(r => r.Rev)];
                saved.Outbox = [.. outbox];
                saved.Peer = [.. HeldEdits()];
                saved.Own = [.. own];
            });
        }
        catch (InvalidDataException)
        {
            try { store.Save(StateName, new Saved { Scope = Scope, Epoch = epoch, Watermark = watermark, Rows = [.. rows.Values.OrderBy(r => r.Rev)], Outbox = [.. outbox], Peer = [.. HeldEdits()], Own = [.. own] }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException) { return; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException) { return; }
        unsaved.Clear();
        dropped.Clear();
        replaced = false;
    }

    /// <summary>A removed toast or notice: the one kind of row that piles up without end. Past
    /// <see cref="OrchestratorSettings.MeshUiTombstoneDays"/> it is left out of the kept copy only; memory and what peers are
    /// compared against still hold it, so a peer on any build sees no difference until this process restarts, and then sends it
    /// once more (M.ORCH-T5569).</summary>
    private static bool IsToastTombstone(MeshUiState.Row row) => row.Deleted && row.Key.StartsWith(MeshUiKeys.Banner, StringComparison.Ordinal);

    /// <summary>Merges <paramref name="saved"/>, kept by any process, into this replica. Rows: within one epoch each key keeps its
    /// higher revision and the watermark the higher one (unless this replica just replaced its rows with a snapshot); a later epoch's
    /// rows replace these. Outbox: every kept edit stays, in this replica's state when it holds it too, except those this replica
    /// answered or replaced; this replica's edits not kept yet are added; an edit held here but no longer kept was answered or
    /// replaced by another process and goes. Of two edits of one key the later stands. An edit held both here and in the row keeps
    /// the copy that failed more sends, marked for replay when either is.</summary>
    private void Absorb(Saved saved)
    {
        if (saved.Epoch == epoch && !replaced)
        {
            foreach (var row in saved.Rows.Where(Shared))
            {
                var old = rows.GetValueOrDefault(row.Key);
                if (MeshUiState.Apply(rows, row)) NoteLost(row.Key, old, row);
            }
            watermark = Math.Max(watermark, saved.Watermark);
            foreach (var edit in saved.Peer ?? []) MergePeer(edit);
        }
        else if (saved.Epoch > epoch)
        {
            if (caughtUp) ReplayAll();
            rows.Clear();
            peer.Clear();
            foreach (var row in saved.Rows.Where(Shared)) MeshUiState.Apply(rows, row);
            (epoch, watermark) = (saved.Epoch, saved.Watermark);
            foreach (var edit in saved.Peer ?? []) MergePeer(edit);
        }
        caughtUp |= watermark > 0;
        var mine = outbox.ToDictionary(o => o.OpId);
        var merged = new List<Op>();
        foreach (var op in saved.Outbox ?? [])
            if (MeshUiKeys.IsShared(op.Key) && !dropped.Contains(op.OpId) && !merged.Exists(o => o.OpId == op.OpId))
                merged.Add(mine.GetValueOrDefault(op.OpId) is { } held ? Later(held, op) : op);
        merged.AddRange(outbox.Where(o => unsaved.Contains(o.OpId) && !merged.Exists(m => m.OpId == o.OpId)));
        foreach (var group in merged.GroupBy(o => o.Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
            foreach (var older in group.OrderByDescending(o => o.At).Skip(1)) Drop(older.OpId);
        outbox.Clear();
        outbox.AddRange(merged.Where(o => !dropped.Contains(o.OpId)).OrderBy(o => o.At));
        // The edits kept here alone merge as the outbox does: another process's join, one it dropped goes, the later of a key stands.
        List<Op> mineOnly = [.. (saved.Own ?? []).Where(o => MeshUiKeys.IsShared(o.Key) && !dropped.Contains(o.OpId))];
        mineOnly.AddRange(own.Where(o => unsaved.Contains(o.OpId) && !mineOnly.Exists(m => m.OpId == o.OpId)));
        own.Clear();
        own.AddRange(mineOnly.GroupBy(o => o.Key, StringComparer.Ordinal).Select(g => g.MaxBy(o => o.At)!).OrderBy(o => o.At));
    }

    private void Raise(List<Change> changes)
    {
        foreach (var change in changes) Changed?.Invoke(this, change);
        List<MeshUiState.Row> taken;
        List<LostEdit> losses;
        lock (gate)
        {
            (taken, losses) = ([.. took], [.. lost]);
            took.Clear();
            lost.Clear();
        }
        if (taken.Count > 0) Took?.Invoke(this, taken);
        foreach (var loss in losses) Overwritten?.Invoke(this, loss);
    }
}
