using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2940: the login lock book in the shared UI state, so a lock or unlock on one node is what every node's
/// <see cref="LoginLocks.Load"/> returns, and the one-time import of each node's local locks loses none of them.</summary>
public sealed class LoginLockSharedTests
{
    private const string Erin = "ohleo199@mindattic.com";
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WeekReset = Now.AddDays(3);
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown()
    {
        LoginLocks.InvalidateLiveCache();
        temps.DeleteAll();
    }

    /// <summary>The shared database as the nodes see it: last writer wins, one revision per write.</summary>
    private sealed class Shared
    {
        public readonly Dictionary<string, MeshUiState.Row> Rows = new(StringComparer.Ordinal);
        private long rev = 1;

        public MeshUiState.Result Write(string key, string? value)
        {
            var row = new MeshUiState.Row(MeshUiState.OwnerScope, key, value, value is null, ++rev, Guid.NewGuid(), "node", null, DateTime.UtcNow);
            Rows[key] = row;
            return new(MeshUiState.Status.Applied, row.Rev, row);
        }

        public MeshUiState.Batch Batch() => new(0, 1, rev, [.. Rows.Values]);
    }

    /// <summary>A node's store whose replica has caught up from the mesh once. Each node has its own database file: replicas on
    /// one file are one machine's processes, which take in each other's rows and edits (M.ORCH-T3043).</summary>
    private JsonStore Node()
    {
        var dir = temps.New();
        var store = new JsonStore(dir, new OrchestratorDb(Path.Combine(dir, "orchestrator.db")));
        new MeshUiReplica(store).Apply(new MeshUiState.Batch(0, 0, 1, []));
        return store;
    }

    private static void CatchUp(JsonStore node, Shared shared) => new MeshUiReplica(node).Apply(shared.Batch());

    private static MeshUiState.Row Row(string key, string? value, long rev, DateTime setAt) =>
        new(MeshUiState.OwnerScope, key, value, value is null, rev, Guid.NewGuid(), "node", null, setAt);

    [Test]
    public void A_lock_written_on_one_node_is_what_Load_returns_on_another()
    {
        var shared = new Shared();
        var (a, b) = (Node(), Node());

        Assert.That(LoginLocks.Lock(a, Erin, "Erin", LoginLocks.ReasonManual, "you", null, Now, shared.Write), Is.Not.Null);
        Assert.That(shared.Rows.Keys, Is.EquivalentTo(new[] { MeshUiKeys.LoginLock(Erin) }));
        Assert.That(LoginLocks.IsLocked(LoginLocks.Load(a), Erin), Is.True, "the writer sees its own lock at once");
        Assert.That(LoginLocks.IsLocked(LoginLocks.Load(b), Erin), Is.False, "not caught up yet");

        CatchUp(b, shared);
        var seen = LoginLocks.For(LoginLocks.Load(b), Erin);
        Assert.That(seen, Is.Not.Null);
        Assert.That(seen!.Reason, Is.EqualTo(LoginLocks.ReasonManual));
        Assert.That(seen.SinceUtc, Is.EqualTo(Now));
        Assert.That(LoginLocks.Lock(b, Erin, "Erin", LoginLocks.ReasonManual, "you", null, Now.AddMinutes(1), shared.Write), Is.Null,
            "already locked in the shared book: a no-op on the other node too");
    }

    [Test]
    public void An_unlock_on_another_node_clears_it_everywhere_and_holds_for_the_week()
    {
        var shared = new Shared();
        var (a, b) = (Node(), Node());
        LoginLocks.Lock(a, Erin, "Erin", LoginLocks.ReasonWeeklyCutoff, "its weekly cutoff", WeekReset, Now, shared.Write);
        CatchUp(b, shared);

        Assert.That(LoginLocks.Unlock(b, Erin, "Erin", "you", Now.AddMinutes(5), WeekReset, shared.Write), Is.Not.Null,
            "the lock is found in the shared book though b never set it");
        Assert.That(shared.Rows[MeshUiKeys.LoginLock(Erin)].Deleted, Is.True);
        Assert.That(shared.Rows.ContainsKey(MeshUiKeys.LoginUnlockedWeek(Erin)), Is.True);

        CatchUp(a, shared);
        Assert.That(LoginLocks.Load(a), Is.Empty);
        Assert.That(LoginLocks.Lock(a, Erin, "Erin", LoginLocks.ReasonWeeklyCutoff, "its weekly cutoff", WeekReset, Now.AddMinutes(6), shared.Write), Is.Null,
            "a's weekly cutoff doesn't re-lock what b unlocked this week");
    }

    [Test]
    public void Without_a_live_replica_the_local_book_is_the_book()
    {
        var shared = new Shared();
        var store = new JsonStore(temps.New());
        LoginLocks.Lock(store, Erin, "Erin", LoginLocks.ReasonManual, "you", null, Now, shared.Write);
        Assert.That(shared.Rows, Is.Empty, "nothing written to a mesh this store isn't following");
        Assert.That(LoginLocks.IsLocked(LoginLocks.Load(store), Erin), Is.True);
    }

    [Test]
    public void The_import_seeds_every_local_lock_but_never_undoes_a_newer_shared_change()
    {
        var book = new LoginLockBook
        {
            Locks =
            [
                new() { Email = "new@example.com", Name = "New", SinceUtc = Now },
                new() { Email = "relocked@example.com", Name = "Relocked", SinceUtc = Now },
                new() { Email = "unlocked@example.com", Name = "Unlocked", SinceUtc = Now },
                new() { Email = "held@example.com", Name = "Held", SinceUtc = Now },
            ],
            UnlockedInWeek = [new() { Email = "week@example.com", WeekResetUtc = WeekReset }],
        };
        var rows = new Dictionary<string, MeshUiState.Row>(StringComparer.Ordinal)
        {
            [MeshUiKeys.LoginLock("relocked@example.com")] = Row(MeshUiKeys.LoginLock("relocked@example.com"), null, 5, Now.AddHours(-1)),
            [MeshUiKeys.LoginLock("unlocked@example.com")] = Row(MeshUiKeys.LoginLock("unlocked@example.com"), null, 6, Now.AddHours(1)),
            [MeshUiKeys.LoginLock("held@example.com")] = Row(MeshUiKeys.LoginLock("held@example.com"), "{\"reason\":\"manual\"}", 7, Now.AddHours(-2)),
        };

        var seeds = LoginLocks.Seeds(book, rows);

        Assert.That(seeds.Select(s => (s.Key, s.BaseRev)), Is.EquivalentTo(new[]
        {
            (MeshUiKeys.LoginLock("new@example.com"), 0L),
            (MeshUiKeys.LoginLock("relocked@example.com"), 5L),
            (MeshUiKeys.LoginUnlockedWeek("week@example.com"), 0L),
        }), "an unlock elsewhere after the local lock, and a lock already shared, stand");
        Assert.That(LoginLocks.SharedLocks(rows.Concat(seeds.Select(s => KeyValuePair.Create(s.Key, Row(s.Key, s.Value, 9, Now))))
            .GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value)).Select(l => l.Email),
            Is.EquivalentTo(new[] { "new@example.com", "relocked@example.com", "held@example.com" }));
    }

    [Test]
    public void Mirroring_makes_the_local_book_the_shared_one_and_keeps_its_log()
    {
        var shared = new Shared();
        shared.Write(MeshUiKeys.LoginLock(Erin), $"{{\"name\":\"Erin\",\"reason\":\"manual\",\"sinceUtc\":\"{Now:O}\",\"by\":\"you\"}}");
        shared.Write(MeshUiKeys.LoginUnlockedWeek("amy@mindattic.com"), $"\"{WeekReset:O}\"");
        var book = new LoginLockBook
        {
            Locks = [new() { Email = "gone@example.com", SinceUtc = Now }],
            Log = [new() { AtUtc = Now, Text = "kept" }],
        };

        Assert.That(LoginLocks.Mirror(book, shared.Rows), Is.True);
        Assert.That(book.Locks.Select(l => l.Email), Is.EqualTo(new[] { Erin }));
        Assert.That(book.UnlockedInWeek.Single().WeekResetUtc, Is.EqualTo(WeekReset));
        Assert.That(book.Log.Single().Text, Is.EqualTo("kept"));
        Assert.That(LoginLocks.Mirror(book, shared.Rows), Is.False, "already the same");
    }

    [Test]
    public void An_unlock_the_store_couldnt_take_isnt_relocked_by_the_daemons_copy_back()
    {
        var shared = new Shared();
        var node = Node();
        LoginLocks.Lock(node, Erin, "Erin", LoginLocks.ReasonManual, "you", null, Now, shared.Write);
        CatchUp(node, shared);
        var daemon = new MeshUiReplica(node);

        Assert.That(LoginLocks.Unlock(node, Erin, "Erin", "you", Now.AddMinutes(5), WeekReset, (_, _) => throw new TimeoutException("store down")),
            Is.Not.Null, "the CLI's unlock queues in its own replica");
        LoginLocks.Share(node, daemon, new OrchestratorSettings());

        Assert.That(node.Load<LoginLockBook>(LoginLocks.StateName).Locks, Is.Empty, "the copy-back mirrors the pending unlock (M.ORCH-T3043)");
        Assert.That(daemon.Pending(MeshUiKeys.LoginLock(Erin)), Is.Not.Null, "the daemon took in the CLI's queued unlock");
        Assert.That(new MeshUiReplica(node).Pending(MeshUiKeys.LoginLock(Erin)), Is.Not.Null, "and it's still kept");
        Assert.That(LoginLocks.Load(node), Is.Empty);
    }

    [Test]
    public void The_login_family_takes_its_lock_and_unlocked_week_only()
    {
        Assert.That(MeshUiKeys.IsShared(MeshUiKeys.LoginLock(Erin)), Is.True);
        Assert.That(MeshUiKeys.IsShared(MeshUiKeys.LoginUnlockedWeek(Erin)), Is.True);
        Assert.That(MeshUiKeys.IsShared($"login/{Erin}/selected"), Is.False);
    }
}
