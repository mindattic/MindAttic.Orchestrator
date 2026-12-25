using System.Data.Common;
using System.Text.Json;
using MindAttic.SideBar.Billing;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Budget;

/// <summary>One login's lock (M.ORCH-T2108, part of the epic's design): set by hand (<see cref="LoginLocks.ReasonManual"/>) or
/// by that login reaching its own weekly cutoff (<see cref="LoginLocks.ReasonWeeklyCutoff"/>, M.ORCH-T2112). Never expires by
/// time, not even at <see cref="WeekResetUtc"/>: only an explicit Unlock clears it.</summary>
public sealed class LoginLock
{
    /// <summary>The locked login's normalized email (<see cref="AccountDirs.Normalize"/>): the key this lock is found by.</summary>
    public string Email { get; set; } = "";
    /// <summary>The login's display name when it was locked, for the log and messages.</summary>
    public string Name { get; set; } = "";
    /// <summary>Why it's locked: <see cref="LoginLocks.ReasonManual"/> or <see cref="LoginLocks.ReasonWeeklyCutoff"/>.</summary>
    public string Reason { get; set; } = LoginLocks.ReasonManual;
    /// <summary>When it was locked (UTC).</summary>
    public DateTime SinceUtc { get; set; }
    /// <summary>Who locked it ("you" for a manual lock; a description for an auto one).</summary>
    public string By { get; set; } = "";
    /// <summary>The weekly reset it was set in, for a <see cref="LoginLocks.ReasonWeeklyCutoff"/> lock; null for a manual one.</summary>
    public DateTime? WeekResetUtc { get; set; }
}

/// <summary>One line of the locks' log: locked or unlocked.</summary>
public sealed class LoginLockEvent
{
    /// <summary>When it happened (UTC).</summary>
    public DateTime AtUtc { get; set; }
    /// <summary>The line itself, e.g. "Erin (ohleo199@mindattic.com) unlocked by you."</summary>
    public string Text { get; set; } = "";
}

/// <summary>Records that <see cref="Email"/> was explicitly unlocked within the weekly window ending
/// <see cref="WeekResetUtc"/>, whatever its lock's reason, so the same weekly cutoff never re-locks it before that reset comes
/// (the epic's decision, 2026-11-23: an owner Unlock holds for the rest of that week).</summary>
public sealed class UnlockedWeek
{
    /// <summary>The unlocked login's normalized email.</summary>
    public string Email { get; set; } = "";
    /// <summary>The reset ending the weekly window it was unlocked in; matched within <see cref="LoginLocks.SameWeekTolerance"/>.</summary>
    public DateTime WeekResetUtc { get; set; }
}

/// <summary>What the database keeps (<see cref="LoginLocks.StateName"/>): the locks in force, their log, and which logins were
/// unlocked out of which weekly window.</summary>
public sealed class LoginLockBook
{
    /// <summary>The locks in force, at most one per login.</summary>
    public List<LoginLock> Locks { get; set; } = [];
    /// <summary>Every lock and unlock, oldest first, the last <see cref="LoginLocks.KeepLog"/> kept.</summary>
    public List<LoginLockEvent> Log { get; set; } = [];
    /// <summary>Per login, the weekly window it was last unlocked in, which its weekly cutoff doesn't re-lock.</summary>
    public List<UnlockedWeek> UnlockedInWeek { get; set; } = [];
}

/// <summary>
/// Lock/unlock a login (M.ORCH-T2108): a locked login (any real login, including the global one, never the API key,
/// <see cref="ApiKeyPerson"/>) can't open a CLI, take dispatched or moved work, or keep running CLIs, until it's unlocked.
/// Kept in orchestrator.db, keyed by normalized email, logged. Set by hand (<c>org lock</c>, right-click Lock) or by
/// <see cref="AutoLock"/> at the login's own weekly cutoff, whatever an <c>org allow</c> says; cleared only by the owner's
/// <see cref="Unlock"/>, which then holds for the rest of that weekly window. Enforcement reads <see cref="Load"/> or
/// <see cref="LiveLocked"/> (M.ORCH-T2114, T2117, T2118, T2123, T2124).
/// In a mesh the book is shared (M.ORCH-T2940, docs/MESH_ARCHITECTURE.md j): once the store's replica of the shared UI state
/// (<see cref="MeshUiReplica"/>) has caught up, the locks in force are its <c>login/{email}/lock</c> rows and the unlocked weeks
/// its <c>login/{email}/unlocked-week</c> rows, the same on every node; <see cref="Lock"/> and <see cref="Unlock"/> write them
/// and poke the peers, and the local book (kept as the fallback and for the log) mirrors them. <see cref="Share"/> imports each
/// node's local locks once, never overwriting a shared row newer than the local lock.
/// </summary>
public static class LoginLocks
{
    /// <summary>The <c>state</c> row they're kept in.</summary>
    public const string StateName = "login-locks";

    /// <summary>A lock the owner set by hand.</summary>
    public const string ReasonManual = "manual";

    /// <summary>A lock the login's own weekly cutoff set.</summary>
    public const string ReasonWeeklyCutoff = "weekly-cutoff";

    /// <summary>How many log lines are kept.</summary>
    public const int KeepLog = OrchestratorSettings.DefaultLoginLockKeepLog;

    /// <summary>What <paramref name="store"/> keeps; empty when nothing is, or it can't be read now.</summary>
    public static LoginLockBook LoadBook(JsonStore? store)
    {
        if (store is null) return new();
        try { return store.Load<LoginLockBook>(StateName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DbException) { return new(); }
    }

    /// <summary>The locks in force: the shared book's when <paramref name="store"/>'s replica is live (<see cref="SharedReplica"/>),
    /// else <paramref name="store"/>'s own; none when it can't be read now (<see cref="LoadBook"/>).</summary>
    public static IReadOnlyList<LoginLock> Load(JsonStore? store) =>
        SharedReplica(store) is { } replica ? SharedLocks(replica.Rows) : LoadBook(store).Locks;

    private static readonly JsonSerializerOptions ValueJson = new(JsonSerializerDefaults.Web);

    /// <summary>The field of a <c>login/{email}/</c> key holding that login's lock.</summary>
    public const string LockField = "lock";

    /// <summary>The field of a <c>login/{email}/</c> key holding the weekly reset its last unlock was in.</summary>
    public const string UnlockedWeekField = "unlocked-week";

    /// <summary><paramref name="store"/>'s replica of the shared UI state once it has caught up from the mesh (its watermark above
    /// 0); null without a store, outside a mesh or before then, when the locks are <paramref name="store"/>'s own book.</summary>
    public static MeshUiReplica? SharedReplica(JsonStore? store)
    {
        if (store is null) return null;
        var replica = new MeshUiReplica(store);
        return replica.Watermark > 0 ? replica : null;
    }

    /// <summary>The email and field a <c>login/{email}/{field}</c> key names; null for any other key.</summary>
    private static (string Email, string Field)? LoginKey(string key) =>
        key.StartsWith(MeshUiKeys.Login, StringComparison.Ordinal) && key.Split('/') is [_, var email, var field] ? (email, field) : null;

    /// <summary>The locks the shared <paramref name="rows"/> hold, each keyed by its row's email; a row that doesn't parse is left out.</summary>
    public static List<LoginLock> SharedLocks(IReadOnlyDictionary<string, MeshUiState.Row> rows) =>
        [.. rows.Values.Select(r => (Row: r, Key: LoginKey(r.Key)))
            .Where(x => x.Key?.Field == LockField && x.Row is { Deleted: false, Value: not null })
            .Select(x =>
            {
                var l = Parse<LoginLock>(x.Row.Value!);
                if (l is not null) l.Email = x.Key!.Value.Email;
                return l;
            })
            .OfType<LoginLock>().OrderBy(l => l.SinceUtc).ThenBy(l => l.Email, StringComparer.Ordinal)];

    /// <summary>The unlocked weeks the shared <paramref name="rows"/> hold.</summary>
    public static List<UnlockedWeek> SharedUnlockedWeeks(IReadOnlyDictionary<string, MeshUiState.Row> rows) =>
        [.. rows.Values.Select(r => (Row: r, Key: LoginKey(r.Key)))
            .Where(x => x.Key?.Field == UnlockedWeekField && x.Row is { Deleted: false, Value: not null })
            .Select(x => Parse<DateTime?>(x.Row.Value!) is { } reset ? new UnlockedWeek { Email = x.Key!.Value.Email, WeekResetUtc = reset } : null)
            .OfType<UnlockedWeek>().OrderBy(u => u.Email, StringComparer.Ordinal)];

    private static T? Parse<T>(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json, ValueJson); }
        catch (JsonException) { return default; }
    }

    private static string ValueOf<T>(T value) => JsonSerializer.Serialize(value, ValueJson);

    /// <summary>One write of the shared book: its key, its JSON value (null deletes) and, for an import, the revision the row must
    /// still be at (0: no row) for it to be written.</summary>
    public sealed record SharedWrite(string Key, string? Value, long BaseRev = 0);

    /// <summary>What importing <paramref name="book"/> into the shared <paramref name="rows"/> writes: each local lock whose key has no
    /// row, or only a tombstone set before the lock was (an unlock elsewhere that the lock came after), and each unlocked week whose
    /// key has no row or an earlier week. A newer shared row stands, so the import never undoes a change made elsewhere since.</summary>
    public static List<SharedWrite> Seeds(LoginLockBook book, IReadOnlyDictionary<string, MeshUiState.Row> rows)
    {
        var writes = new List<SharedWrite>();
        foreach (var l in book.Locks)
        {
            if (AccountDirs.Normalize(l.Email) is not { } email || ApiKeyPerson.Is(email)) continue;
            var key = MeshUiKeys.LoginLock(email);
            if (!MeshUiKeys.IsShared(key)) continue;
            var row = rows.GetValueOrDefault(key);
            if (row is null || row.Deleted && row.SetAt < l.SinceUtc)
                writes.Add(new(key, ValueOf(new LoginLock { Email = email, Name = l.Name, Reason = l.Reason, SinceUtc = l.SinceUtc, By = l.By, WeekResetUtc = l.WeekResetUtc }), row?.Rev ?? 0));
        }
        foreach (var u in book.UnlockedInWeek)
        {
            if (AccountDirs.Normalize(u.Email) is not { } email) continue;
            var key = MeshUiKeys.LoginUnlockedWeek(email);
            if (!MeshUiKeys.IsShared(key)) continue;
            var row = rows.GetValueOrDefault(key);
            var held = row is { Deleted: false, Value: { } v } ? Parse<DateTime?>(v) : null;
            if (row is null || held is { } h && h < u.WeekResetUtc - SameWeekTolerance)
                writes.Add(new(key, ValueOf(u.WeekResetUtc), row?.Rev ?? 0));
        }
        return writes;
    }

    /// <summary>Makes <paramref name="book"/>'s locks and unlocked weeks the shared <paramref name="rows"/>' (its log is its own);
    /// true when that changed anything.</summary>
    public static bool Mirror(LoginLockBook book, IReadOnlyDictionary<string, MeshUiState.Row> rows)
    {
        var locks = SharedLocks(rows);
        var unlocked = SharedUnlockedWeeks(rows);
        if (ValueOf(locks) == ValueOf(book.Locks) && ValueOf(unlocked) == ValueOf(book.UnlockedInWeek)) return false;
        (book.Locks, book.UnlockedInWeek) = (locks, unlocked);
        return true;
    }

    /// <summary>
    /// Imports <paramref name="store"/>'s local book into the shared one (<see cref="Seeds"/>, each written only while its row is
    /// unchanged), pokes the peers, then mirrors the shared book back into the local one. Nothing to import and a replica not yet
    /// caught up: nothing is read or written. First takes in the edits other processes queued in the replica's row
    /// (<see cref="MeshUiReplica.Sync"/>), so an unlock still waiting for the store is mirrored as an unlock, not undone by the
    /// copy-back (M.ORCH-T3043). Run by the daemon after each catch-up of <paramref name="replica"/>; throws what
    /// <see cref="MeshUiState"/> throws, before mirroring, so a failed import is tried again next time.
    /// </summary>
    public static int Share(JsonStore store, MeshUiReplica replica, OrchestratorSettings settings, MeshUiState? state = null)
    {
        replica.Sync();
        var seeds = Seeds(LoadBook(store), replica.Rows);
        if (seeds.Count == 0 && replica.Watermark <= 0) return 0;
        var written = 0;
        if (seeds.Count > 0 && (state ??= store.Db.MeshShare is { } mesh ? MeshUiState.For(settings, mesh) : null) is { } shared)
        {
            if (replica.Watermark <= 0)
            {
                replica.CatchUp(shared);
                seeds = Seeds(LoadBook(store), replica.Rows);
            }
            long top = 0;
            var kept = Mesh.KeptNode.Here();
            foreach (var seed in seeds)
            {
                if (kept is not null && !kept.Shares(seed.Key, seed.Value))
                {
                    replica.Edit(seed.Key, seed.Value);
                    continue;
                }
                var result = shared.SetIfUnchanged(seed.Key, seed.Value, seed.BaseRev, Guid.NewGuid());
                if (result.Current is { } current) replica.Apply(current);
                if (result.Status == MeshUiState.Status.Applied) { written++; top = Math.Max(top, result.Rev); }
            }
            if (top > 0) Announce(top, replica.Epoch, () => settings);
        }
        if (replica.Watermark > 0 || written > 0)
        {
            var rows = replica.Rows;
            var changed = false;
            store.Update<LoginLockBook>(StateName, book => changed = Mirror(book, rows));
            if (changed) InvalidateLiveCache();
        }
        return written;
    }

    /// <summary>Tells the peers, and this machine's daemon and dashboards, that revision <paramref name="rev"/> was written.</summary>
    private static void Announce(long rev, long epoch, Func<OrchestratorSettings> settings)
    {
        MeshPoker.PokeUi(rev, epoch, settings);
        MeshPokeBus.TrySend(new MeshPokeEvent { What = MeshPokeBus.Ui, Rev = rev, Epoch = epoch });
    }

    /// <summary>Writes <paramref name="writes"/> to the shared book through <paramref name="share"/> (null: straight to the mesh
    /// database, poking the peers), each answer applied to <paramref name="replica"/>; a write the store can't take now waits in
    /// the replica's outbox.</summary>
    private static void Publish(JsonStore store, MeshUiReplica replica, IReadOnlyList<SharedWrite> writes, Func<string, string?, MeshUiState.Result>? share)
    {
        share ??= store.Db.MeshShare is { } mesh && MeshUiState.For(store.LoadSettings(), mesh) is { } state
            ? (key, value) =>
            {
                var result = value is null ? state.Delete(key, Guid.NewGuid()) : state.Set(key, value, Guid.NewGuid());
                Announce(result.Rev, replica.Epoch, store.LoadSettings);
                return result;
            }
            : null;
        foreach (var write in writes)
        {
            // On a member's own machine the replica decides what leaves it (M.ORCH-T5006).
            if (share is not null && Mesh.KeptNode.Here() is null)
                try
                {
                    if (share(write.Key, write.Value).Current is { } current) replica.Apply(current);
                    continue;
                }
                catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or IOException)
                {
                    try { OrchestratorLog.For("Org").Warning("Couldn't write {Key:l} to the shared UI state now, queued: {Message:l}", write.Key, ex.Message); }
                    catch (Exception logEx) when (logEx is IOException or InvalidOperationException) { }
                }
            replica.Edit(write.Key, write.Value);
        }
    }

    /// <summary><paramref name="email"/>'s lock, or null when it isn't locked.</summary>
    public static LoginLock? For(IEnumerable<LoginLock>? locks, string? email) =>
        email is not { Length: > 0 } ? null
        : locks?.FirstOrDefault(l => string.Equals(l.Email, email, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when <paramref name="email"/> is locked.</summary>
    public static bool IsLocked(IEnumerable<LoginLock>? locks, string? email) => For(locks, email) is not null;

    /// <summary>
    /// Why an explicit open (<c>orchestrator start --account</c>, <c>org start</c>, <c>machine start --login</c>, and a ticket
    /// dispatched to its assignee's login, M.ORCH-T2124) refuses <paramref name="email"/>'s login: "<paramref name="who"/> is
    /// locked (manual since Tue 5:00 PM): orchestrator org unlock <paramref name="who"/>" (no trailing period, so a caller can add
    /// its own). Null while it isn't locked.
    /// </summary>
    public static string? Refusal(IEnumerable<LoginLock>? locks, string? email, string who) =>
        For(locks, email) is { } locked ? $"{who} is locked ({locked.Reason} since {WeeklyAllowances.When(locked.SinceUtc)}): orchestrator org unlock {who}" : null;

    /// <summary>Every locked login's email.</summary>
    public static IReadOnlyList<string> LockedEmails(IEnumerable<LoginLock>? locks) => [.. (locks ?? []).Select(l => l.Email)];

    private static readonly object liveGate = new();
    private static (DateTime At, IReadOnlySet<string> Emails) liveLocked = (DateTime.MinValue, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>The live database's locked logins' emails, read at most every few seconds; none when it can't be read.</summary>
    public static IReadOnlySet<string> LiveLocked()
    {
        var now = DateTime.UtcNow;
        lock (liveGate)
        {
            if (now - liveLocked.At < TimeSpan.FromSeconds(10)) return liveLocked.Emails;
            IReadOnlySet<string> emails;
            try { emails = LockedEmails(Load(new JsonStore())).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DbException) { emails = liveLocked.Emails; }
            liveLocked = (now, emails);
            return emails;
        }
    }

    /// <summary>Clears <see cref="LiveLocked"/>'s cache, so its next call rereads the database: after a local Lock/Unlock or a
    /// pushed <see cref="StateName"/> change, rather than waiting out the cache.</summary>
    public static void InvalidateLiveCache()
    {
        lock (liveGate) liveLocked = (DateTime.MinValue, liveLocked.Emails);
    }

    /// <summary>Two readings of one weekly reset (the statusline's and the meter probe's) differ by seconds; resets of
    /// different weeks are days apart.</summary>
    public static readonly TimeSpan SameWeekTolerance = TimeSpan.FromHours(1);

    /// <summary>True when <paramref name="email"/> was already unlocked in the weekly window ending
    /// <paramref name="weekResetUtc"/> (within <see cref="SameWeekTolerance"/>), so that same window's cutoff must not re-lock it.</summary>
    public static bool UnlockedThisWeek(IEnumerable<UnlockedWeek>? unlocked, string? email, DateTime weekResetUtc) =>
        email is { Length: > 0 } &&
        (unlocked ?? []).Any(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase) && (u.WeekResetUtc - weekResetUtc).Duration() < SameWeekTolerance);

    /// <summary>
    /// Locks <paramref name="email"/>'s login, keyed by its normalized form (never the API key's, <see cref="ApiKeyPerson"/>).
    /// Idempotent: already locked, this is a no-op (the existing lock's reason and time are kept) and nothing is logged. A
    /// <see cref="ReasonWeeklyCutoff"/> lock is also a no-op when <paramref name="weekResetUtc"/>'s window was already
    /// unlocked (<see cref="UnlockedThisWeek"/>). Returns the lock as stored, or null when nothing was (or needed to be) done.
    /// With the shared book live (<see cref="SharedReplica"/>) both checks read it and the lock is written to it as well, through
    /// <paramref name="share"/> (key, JSON value or null to delete; null: the mesh database).
    /// </summary>
    public static LoginLock? Lock(JsonStore store, string email, string name, string reason, string by, DateTime? weekResetUtc, DateTime nowUtc,
        Func<string, string?, MeshUiState.Result>? share = null)
    {
        if (ApiKeyPerson.Is(email)) return null;
        var normalized = AccountDirs.Normalize(email);
        if (normalized is null) return null;
        var replica = SharedReplica(store);
        var rows = replica?.Rows;
        LoginLock? result = null;
        store.Update<LoginLockBook>(StateName, book =>
        {
            if (For(rows is null ? book.Locks : SharedLocks(rows), normalized) is not null) return;
            var unlocked = rows is null ? book.UnlockedInWeek : [.. SharedUnlockedWeeks(rows), .. book.UnlockedInWeek];
            if (reason == ReasonWeeklyCutoff && weekResetUtc is { } reset && UnlockedThisWeek(unlocked, normalized, reset)) return;
            result = new LoginLock { Email = normalized, Name = name, Reason = reason, SinceUtc = nowUtc, By = by, WeekResetUtc = weekResetUtc };
            book.Locks.RemoveAll(l => string.Equals(l.Email, normalized, StringComparison.OrdinalIgnoreCase));
            book.Locks.Add(result);
            Say(book, nowUtc, $"{name} ({normalized}) locked by {by}" + (reason == ReasonWeeklyCutoff ? " at its weekly cutoff." : "."));
        });
        if (result is not null && replica is not null)
            Publish(store, replica, [new(MeshUiKeys.LoginLock(normalized), ValueOf(result))], share);
        return result;
    }

    /// <summary>
    /// Locks <paramref name="email"/>'s login with <see cref="ReasonWeeklyCutoff"/> when <paramref name="usage"/>'s week is at or
    /// past <paramref name="weeklyCutoff"/>, keyed to that week's reset; a no-op when nothing's usable yet, it's already
    /// locked, or that same weekly window was already unlocked (<see cref="Lock"/>). Never unlocks anything, not even at the
    /// reset: only an explicit Unlock does. Resolved (epic M.ORCH-T2108, 2026-11-23): fires regardless of any active
    /// <c>org allow</c> for <paramref name="email"/> — reaching 100% of the week must stay impossible no matter what.
    /// </summary>
    public static LoginLock? AutoLock(JsonStore store, string email, string name, ReportedUsage? usage, int weeklyCutoff, DateTime nowUtc) =>
        ReportedUsage.Usable(usage?.Week, nowUtc) is { } week && week.Percent >= weeklyCutoff
            ? Lock(store, email, name, ReasonWeeklyCutoff, "its weekly cutoff", week.ResetUtc, nowUtc)
            : null;

    /// <summary>Unlocks <paramref name="email"/>'s login; logged. Whatever the lock's reason, the weekly window it's unlocked in
    /// (<paramref name="weekResetUtc"/>, the login's current week reset when the caller knows it, else the one the lock was set
    /// in) is recorded in <see cref="LoginLockBook.UnlockedInWeek"/>, so the owner's Unlock holds for the rest of that week: the
    /// login's weekly cutoff doesn't re-lock it before the reset. The line said, or null when it wasn't locked. With the shared
    /// book live the lock is looked for there, and its deletion and the unlocked week are written to it as well (<see cref="Lock"/>).</summary>
    public static string? Unlock(JsonStore store, string email, string name, string by, DateTime nowUtc, DateTime? weekResetUtc = null,
        Func<string, string?, MeshUiState.Result>? share = null)
    {
        var normalized = AccountDirs.Normalize(email) ?? email;
        var replica = SharedReplica(store);
        var rows = replica?.Rows;
        string? line = null;
        DateTime? unlockedWeek = null;
        store.Update<LoginLockBook>(StateName, book =>
        {
            if (For(rows is null ? book.Locks : SharedLocks(rows), normalized) is not { } existing) return;
            book.Locks.RemoveAll(l => string.Equals(l.Email, normalized, StringComparison.OrdinalIgnoreCase));
            if ((weekResetUtc ?? existing.WeekResetUtc) is { } reset)
            {
                book.UnlockedInWeek.RemoveAll(u => string.Equals(u.Email, normalized, StringComparison.OrdinalIgnoreCase));
                book.UnlockedInWeek.Add(new UnlockedWeek { Email = normalized, WeekResetUtc = reset });
                unlockedWeek = reset;
            }
            line = $"{name} ({normalized}) unlocked by {by}.";
            Say(book, nowUtc, line);
        });
        if (line is not null && replica is not null)
            Publish(store, replica,
                [new(MeshUiKeys.LoginLock(normalized), null), .. unlockedWeek is { } week ? [new SharedWrite(MeshUiKeys.LoginUnlockedWeek(normalized), ValueOf(week))] : Array.Empty<SharedWrite>()],
                share);
        return line;
    }

    private static void Say(LoginLockBook book, DateTime nowUtc, string line)
    {
        book.Log.Add(new LoginLockEvent { AtUtc = nowUtc, Text = line });
        if (book.Log.Count > BudgetTunables.LoginLockKeepLog) book.Log.RemoveRange(0, book.Log.Count - BudgetTunables.LoginLockKeepLog);
        try { OrchestratorLog.For("Org").Information("{Lock:l}", line); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }
}
