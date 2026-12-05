using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3020: the local replica keeps rows, epoch and watermark in the <c>mesh-ui</c> state row, takes a snapshot on an
/// epoch change, applies only higher revisions, and announces each changed key once.</summary>
public sealed class MeshUiReplicaTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private JsonStore Store() => new(Path.Combine(temps.New(), "store"));

    private static MeshUiState.Row Row(string key, long rev, string? value = "1", bool deleted = false) =>
        new(MeshUiState.OwnerScope, key, value, deleted, rev, Guid.NewGuid(), "rig", null, new DateTime(2026, 12, 4, 21, 0, 0, DateTimeKind.Utc));

    private static MeshUiState.Batch Batch(long epoch, long from, params MeshUiState.Row[] rows) =>
        new(epoch, from, rows.Length > 0 ? rows.Max(r => r.Rev) : from, rows);

    [Test]
    public void A_delta_applies_only_higher_revisions_and_moves_the_watermark()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(Batch(1, 0, Row("banner/a", 5, "\"five\""), Row("banner/b", 6)));
        var changes = replica.Apply(Batch(1, 6, Row("banner/a", 4, "\"old\""), Row("banner/b", 8, "\"eight\""), Row("banner/c", 9)));
        Assert.That(changes.Select(c => c.Key), Is.EquivalentTo(new[] { "banner/b", "banner/c" }));
        Assert.That(replica.Value("banner/a"), Is.EqualTo("\"five\""));
        Assert.That(replica.Value("banner/b"), Is.EqualTo("\"eight\""));
        Assert.That(replica.Watermark, Is.EqualTo(9));
        Assert.That(replica.Epoch, Is.EqualTo(1));
    }

    [Test]
    public void An_epoch_change_replaces_every_row_and_announces_only_what_differs()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(Batch(1, 0, Row("banner/same", 50, "\"x\""), Row("banner/moved", 51, "\"old\""), Row("banner/gone", 52)));
        var changes = replica.Apply(Batch(2, 10, Row("banner/same", 3, "\"x\""), Row("banner/moved", 4, "\"new\""), Row("banner/added", 5)));
        Assert.That(changes.Select(c => (c.Key, c.New is null)), Is.EquivalentTo(new[] { ("banner/moved", false), ("banner/gone", true), ("banner/added", false) }));
        Assert.That(replica.Epoch, Is.EqualTo(2));
        Assert.That(replica.Watermark, Is.EqualTo(5), "revisions rewound with the restore, so the watermark follows them down");
        Assert.That(replica.Get("banner/same")!.Rev, Is.EqualTo(3));
        Assert.That(replica.Get("banner/gone"), Is.Null);
    }

    [Test]
    public void A_pushed_row_merges_but_leaves_the_watermark_alone()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(Batch(1, 0, Row("banner/a", 5)));
        Assert.That(replica.Apply(Row("banner/b", 20, "\"pushed\"")), Has.Count.EqualTo(1));
        Assert.That(replica.Apply(Row("banner/b", 20, "\"pushed\"")), Is.Empty, "a duplicate push changes nothing");
        Assert.That(replica.Value("banner/b"), Is.EqualTo("\"pushed\""));
        Assert.That(replica.Watermark, Is.EqualTo(5), "revisions 6 to 19 may not have arrived yet");
    }

    [Test]
    public void Changed_is_raised_once_per_key_with_the_old_and_new_rows()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(Batch(1, 0, Row("banner/a", 1, "\"one\"")));
        var seen = new List<MeshUiReplica.Change>();
        replica.Changed += (_, change) => seen.Add(change);
        replica.Apply(Batch(1, 1, Row("banner/a", 2, "\"two\""), Row("banner/a", 3, "\"three\""), Row("banner/b", 4, null, deleted: true)));
        Assert.That(seen.Select(c => c.Key), Is.EquivalentTo(new[] { "banner/a", "banner/b" }));
        var a = seen.Single(c => c.Key == "banner/a");
        Assert.That((a.Old!.Value, a.New!.Value), Is.EqualTo(("\"one\"", "\"three\"")));
        Assert.That(replica.Value("banner/b"), Is.Null, "a tombstone has no value");
        Assert.That(replica.Get("banner/b")!.Deleted, Is.True);
    }

    [Test]
    public void A_restart_starts_from_the_persisted_replica()
    {
        var store = Store();
        var first = new MeshUiReplica(store);
        first.Apply(Batch(3, 0, Row("sidebar/expand/rig|a@b", 7, "true"), Row("tab/s/name", 9, "\"build\"")));
        var restarted = new MeshUiReplica(store);
        Assert.That(restarted.Epoch, Is.EqualTo(3));
        Assert.That(restarted.Watermark, Is.EqualTo(9));
        Assert.That(restarted.Value("tab/s/name"), Is.EqualTo("\"build\""));
        Assert.That(restarted.Get("sidebar/expand/rig|a@b")!.Rev, Is.EqualTo(7));
    }

    [Test]
    public void A_replica_of_another_scope_starts_empty()
    {
        var store = Store();
        new MeshUiReplica(store, "org-1").Apply(Batch(1, 0, Row("banner/a", 1) with { Scope = "org-1" }));
        var owner = new MeshUiReplica(store);
        Assert.That(owner.Rows, Is.Empty);
        Assert.That(owner.Watermark, Is.EqualTo(0));
    }
}

/// <summary>M.ORCH-T3023: a local edit shows at once pending with its op id, waits in the kept outbox, retries with jittered backoff,
/// and a lower-revision row arriving for a pending key never flicks the value back.</summary>
public sealed class MeshUiOutboxTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    /// <summary>A little after any edit a test makes, so every new edit is due.</summary>
    private readonly DateTime At = DateTime.UtcNow.AddMinutes(1);

    /// <summary>mesh_ui_set in memory: one revision clock, last writer wins, an op id already seen answers its first revision.</summary>
    private sealed class FakeStore
    {
        public readonly Dictionary<string, MeshUiState.Row> Rows = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, long> seen = [];
        public long Rev;
        public bool Down;
        public int Sends;
        public readonly List<bool> Replays = [];

        public MeshUiState.Result Send(MeshUiReplica.Op op)
        {
            Sends++;
            if (Down) throw new TimeoutException("store unreachable");
            Replays.Add(op.Replay);
            if (seen.TryGetValue(op.OpId, out var first)) return new(MeshUiState.Status.Duplicate, first, Rows.GetValueOrDefault(op.Key));
            if (op.Replay && Rows.GetValueOrDefault(op.Key) is { } standing && standing.Rev > op.BaseRev)
                return new(MeshUiState.Status.Conflict, standing.Rev, standing);
            var row = Write(op.Key, op.Deleted ? null : op.Value, op.OpId);
            seen[op.OpId] = row.Rev;
            return new(MeshUiState.Status.Applied, row.Rev, row);
        }

        public MeshUiState.Row Write(string key, string? value, Guid? opId = null, string by = "rig", DateTime? at = null)
        {
            var row = new MeshUiState.Row(MeshUiState.OwnerScope, key, value, value is null, ++Rev, opId ?? Guid.NewGuid(), by, null, at ?? new DateTime(2026, 12, 4, 21, 0, 0, DateTimeKind.Utc));
            Rows[key] = row;
            return row;
        }

        public MeshUiState.Batch Since(long watermark) =>
            new(1, watermark, Rev, [.. Rows.Values.Where(r => r.Rev > watermark).OrderBy(r => r.Rev)]);
    }

    [Test]
    public void An_edit_shows_at_once_pending_with_its_op_id()
    {
        var replica = new MeshUiReplica(null);
        var seen = new List<MeshUiReplica.Change>();
        replica.Changed += (_, change) => seen.Add(change);
        var op = replica.Edit("banner/a", "\"mine\"");
        Assert.That(replica.Value("banner/a"), Is.EqualTo("\"mine\""));
        Assert.That(replica.Pending("banner/a")!.OpId, Is.EqualTo(op.OpId));
        Assert.That(replica.Get("banner/a")!.OpId, Is.EqualTo(op.OpId));
        Assert.That(seen.Single().New!.Value, Is.EqualTo("\"mine\""));
        Assert.Throws<ArgumentException>(() => replica.Edit("selected", "\"x\""), "a key outside the registry is refused");
    }

    [Test]
    public void A_pending_key_survives_a_lower_revision_row_and_shows_the_newer_after_the_ack()
    {
        var server = new FakeStore();
        server.Write("banner/a", "\"old\"");
        var replica = new MeshUiReplica(null);
        replica.Apply(server.Since(0));
        replica.Edit("banner/a", "\"mine\"");
        var stale = server.Write("banner/a", "\"theirs\"");
        Assert.That(replica.Apply(stale), Is.Empty, "a pending key's row merges underneath unannounced");
        Assert.That(replica.Apply(server.Since(0)), Is.Empty);
        Assert.That(replica.Value("banner/a"), Is.EqualTo("\"mine\""), "the value never flicks back while pending");
        Assert.That(replica.Flush(server.Send, 500, 30000, At), Is.EqualTo(1));
        Assert.That(replica.Pending("banner/a"), Is.Null);
        Assert.That(replica.Value("banner/a"), Is.EqualTo("\"mine\""), "the ack is newer than the row that arrived while pending");
        Assert.That(replica.Get("banner/a")!.Rev, Is.EqualTo(server.Rev));
        Assert.That(replica.Apply(stale), Is.Empty, "a lower revision after the ack changes nothing");
    }

    [Test]
    public void A_failed_send_backs_off_and_retries_later()
    {
        var server = new FakeStore { Down = true };
        var replica = new MeshUiReplica(null);
        replica.Edit("banner/a", "1");
        replica.Edit("banner/b", "2");
        Assert.That(replica.Flush(server.Send, 500, 30000, At), Is.EqualTo(0));
        Assert.That(server.Sends, Is.EqualTo(1), "an unreachable store stops the pass");
        Assert.That(replica.Outbox.Select(o => o.Attempts), Is.EqualTo(new[] { 1, 1 }));
        Assert.That(replica.Outbox.All(o => o.NextAt >= At.AddMilliseconds(250) && o.NextAt <= At.AddMilliseconds(500)), Is.True);
        server.Down = false;
        Assert.That(replica.Flush(server.Send, 500, 30000, At.AddMilliseconds(100)), Is.EqualTo(0), "nothing is due yet");
        Assert.That(replica.Flush(server.Send, 500, 30000, At.AddSeconds(1)), Is.EqualTo(2));
        Assert.That(replica.Outbox, Is.Empty);
        Assert.That(server.Rows["banner/b"].Value, Is.EqualTo("2"));
    }

    [Test]
    public void Backoff_doubles_up_to_the_cap_with_jitter_in_the_upper_half()
    {
        Assert.That(MeshUiReplica.Backoff(1, 500, 30000, 0), Is.EqualTo(TimeSpan.FromMilliseconds(250)));
        Assert.That(MeshUiReplica.Backoff(1, 500, 30000, 1), Is.EqualTo(TimeSpan.FromMilliseconds(500)));
        Assert.That(MeshUiReplica.Backoff(3, 500, 30000, 1), Is.EqualTo(TimeSpan.FromMilliseconds(2000)));
        Assert.That(MeshUiReplica.Backoff(40, 500, 30000, 1), Is.EqualTo(TimeSpan.FromMilliseconds(30000)));
    }

    [Test]
    public void The_outbox_replays_after_a_restart()
    {
        var store = new JsonStore(Path.Combine(temps.New(), "store"));
        var server = new FakeStore();
        var first = new MeshUiReplica(store);
        var op = first.Edit("tab/s/name", "\"build\"");
        first.Edit("banner/gone", null);
        var restarted = new MeshUiReplica(store);
        Assert.That(restarted.Pending("tab/s/name")!.OpId, Is.EqualTo(op.OpId), "the same op id, so a send before the restart isn't doubled");
        Assert.That(restarted.Value("tab/s/name"), Is.EqualTo("\"build\""));
        Assert.That(restarted.Get("banner/gone")!.Deleted, Is.True);
        Assert.That(restarted.Flush(server.Send, 500, 30000, At.AddMinutes(1)), Is.EqualTo(2));
        Assert.That(server.Rows["tab/s/name"].OpId, Is.EqualTo(op.OpId));
        Assert.That(server.Rows["banner/gone"].Deleted, Is.True);
        Assert.That(new MeshUiReplica(store).Outbox, Is.Empty, "the answered outbox is kept empty");
    }

    [Test]
    public void Two_replicas_on_one_store_each_queue_an_edit_offline_and_both_replay()
    {
        var store = new JsonStore(Path.Combine(temps.New(), "store"));
        var server = new FakeStore { Down = true };
        var (daemon, cli) = (new MeshUiReplica(store), new MeshUiReplica(store));
        var mine = daemon.Edit("banner/a", "\"daemon\"");
        var theirs = cli.Edit("banner/b", "\"cli\"");
        Assert.That(daemon.Flush(server.Send, 500, 30000, At), Is.EqualTo(0));
        Assert.That(cli.Flush(server.Send, 500, 30000, At), Is.EqualTo(0));
        Assert.That(new MeshUiReplica(store).Outbox.Select(o => o.OpId), Is.EquivalentTo(new[] { mine.OpId, theirs.OpId }),
            "neither save dropped the other's edit (M.ORCH-T3043)");

        server.Down = false;
        Assert.That(daemon.Flush(server.Send, 500, 30000, At.AddMinutes(5)), Is.EqualTo(2), "the daemon replays the CLI's edit too");
        Assert.That(server.Rows["banner/a"].OpId, Is.EqualTo(mine.OpId));
        Assert.That(server.Rows["banner/b"].OpId, Is.EqualTo(theirs.OpId));
        Assert.That(server.Replays.Skip(server.Replays.Count - 2), Is.All.True, "both waited through the outage, so both replay if-unchanged");
        Assert.That(new MeshUiReplica(store).Outbox, Is.Empty);
        var sends = server.Sends;
        Assert.That(cli.Flush(server.Send, 500, 30000, At.AddMinutes(10)), Is.EqualTo(0));
        Assert.That(cli.Outbox, Is.Empty, "an edit another process got answered leaves this one's outbox too");
        Assert.That(server.Sends, Is.EqualTo(sends), "and isn't sent twice");
    }

    [Test]
    public void A_process_saving_its_snapshot_keeps_another_process_pending_edit()
    {
        var store = new JsonStore(Path.Combine(temps.New(), "store"));
        var server = new FakeStore();
        server.Write("banner/x", "\"x\"");
        var daemon = new MeshUiReplica(store);
        var cli = new MeshUiReplica(store);
        var op = cli.Edit("banner/a", "\"mine\"");
        daemon.Apply(server.Since(0));
        var kept = new MeshUiReplica(store);
        Assert.That(kept.Pending("banner/a")?.OpId, Is.EqualTo(op.OpId), "the daemon's save merged the CLI's outbox in (M.ORCH-T3043)");
        Assert.That(kept.Value("banner/x"), Is.EqualTo("\"x\""), "and kept its own snapshot");
        Assert.That(kept.Watermark, Is.EqualTo(server.Rev));
        Assert.That(daemon.Pending("banner/a")?.OpId, Is.EqualTo(op.OpId));

        daemon.Apply(server.Write("banner/y", "\"y\""));
        var next = cli.Edit("banner/b", "\"two\"");
        kept = new MeshUiReplica(store);
        Assert.That(kept.Value("banner/x"), Is.EqualTo("\"x\""), "the CLI's save kept the daemon's rows");
        Assert.That(kept.Value("banner/y"), Is.EqualTo("\"y\""));
        Assert.That(kept.Outbox.Select(o => o.OpId), Is.EquivalentTo(new[] { op.OpId, next.OpId }));
    }

    [Test]
    public void A_duplicate_op_id_is_idempotent()
    {
        var server = new FakeStore();
        var replica = new MeshUiReplica(null);
        var op = replica.Edit("banner/a", "\"mine\"");
        var first = server.Send(op);
        Assert.That(replica.Flush(_ => throw new TimeoutException("the answer was lost"), 500, 30000, At), Is.EqualTo(0));
        Assert.That(replica.Flush(server.Send, 500, 30000, At.AddMinutes(1)), Is.EqualTo(1));
        Assert.That(server.Rev, Is.EqualTo(first.Rev), "the retry took no new revision");
        Assert.That(replica.Get("banner/a")!.Rev, Is.EqualTo(first.Rev), "the duplicate answers the first revision");
        Assert.That(replica.Outbox, Is.Empty);
    }

    [Test]
    public void Replicas_converge_when_rows_are_shuffled_duplicated_or_dropped()
    {
        var random = new Random(3023);
        var server = new FakeStore();
        var keys = new[] { "banner/a", "banner/b", "banner/c", "tab/s/name" };
        var a = new MeshUiReplica(null);
        var b = new MeshUiReplica(null);
        a.Apply(server.Since(0));
        b.Apply(server.Since(0));
        var pushed = new List<MeshUiState.Row>();
        long caughtUpTo = 0;
        for (var i = 0; i < 60; i++)
        {
            var key = keys[random.Next(keys.Length)];
            var value = random.Next(5) == 0 ? null : $"{i}";
            switch (random.Next(3))
            {
                case 0: a.Edit(key, value); break;
                case 1: b.Edit(key, value); break;
                default: pushed.Add(server.Write(key, value)); break;
            }
            if (random.Next(4) == 0) a.Flush(server.Send, 1, 1, At.AddMinutes(i));
            if (random.Next(4) == 0) b.Flush(server.Send, 1, 1, At.AddMinutes(i));
            if (i == 30) { a.Apply(server.Since(0)); caughtUpTo = server.Rev; }
        }
        a.Flush(server.Send, 1, 1, At.AddDays(1));
        b.Flush(server.Send, 1, 1, At.AddDays(1));
        var all = server.Rows.Values.Concat(pushed).ToList();
        foreach (var row in all.Concat(all).OrderBy(_ => random.Next()).Where(_ => random.Next(3) > 0)) a.Apply(row);
        a.Apply(server.Since(caughtUpTo));
        foreach (var row in all.OrderBy(r => r.Rev)) b.Apply(row);
        Assert.That(a.Outbox, Is.Empty);
        Assert.That(b.Outbox, Is.Empty);
        var expected = server.Rows.ToDictionary(p => p.Key, p => (p.Value.Value, p.Value.Rev));
        Assert.That(a.Rows.ToDictionary(p => p.Key, p => (p.Value.Value, p.Value.Rev)), Is.EquivalentTo(expected));
        Assert.That(b.Rows.ToDictionary(p => p.Key, p => (p.Value.Value, p.Value.Rev)), Is.EquivalentTo(expected));
    }

    [Test]
    public void Replay_after_an_epoch_change_uses_if_unchanged()
    {
        var server = new FakeStore();
        server.Write("banner/a", "\"old\"");
        var replica = new MeshUiReplica(null);
        replica.Apply(server.Since(0));
        var op = replica.Edit("banner/a", "\"mine\"");
        Assert.That(op.Replay, Is.False, "a live edit goes out last writer wins");
        replica.Apply(new MeshUiState.Batch(2, 0, server.Rev, [.. server.Rows.Values]));
        Assert.That(replica.Pending("banner/a")!.Replay, Is.True, "a restore marks the outbox for replay");
        Assert.That(replica.Flush(server.Send, 500, 30000, At), Is.EqualTo(1));
        Assert.That(server.Replays, Is.EqualTo(new[] { true }));
        Assert.That(server.Rows["banner/a"].Value, Is.EqualTo("\"mine\""), "unchanged since its base revision, so it is written");

        var stale = new MeshUiReplica(null);
        stale.Apply(server.Since(0));
        stale.Edit("banner/b", "1");
        Assert.That(stale.Flush(server.Send, 500, 30000, At, storeEpoch: () => 7), Is.EqualTo(1));
        Assert.That(server.Replays.Last(), Is.True, "the store's epoch moved before the replica caught up, so the edit replays");
        Assert.That(stale.Flush(_ => throw new AssertionException("nothing is due"), 500, 30000, At, storeEpoch: () => throw new AssertionException("not read")), Is.EqualTo(0));
    }

    [Test]
    public void A_refused_replay_raises_a_notice_with_the_machine_and_time_that_changed_it()
    {
        var server = new FakeStore();
        server.Write("banner/a", "\"old\"");
        var replica = new MeshUiReplica(null);
        replica.Apply(server.Since(0));
        var refusals = new List<MeshUiReplica.Refusal>();
        replica.NotApplied += (_, refusal) => refusals.Add(refusal);
        server.Down = true;
        replica.Edit("banner/a", "\"mine\"");
        Assert.That(replica.Flush(server.Send, 500, 30000, At), Is.EqualTo(0));
        Assert.That(replica.Pending("banner/a")!.Replay, Is.True, "an edit that waited through an outage replays");
        var changedAt = new DateTime(2026, 12, 4, 21, 14, 0, DateTimeKind.Utc);
        server.Write("banner/a", "\"theirs\"", by: "laptop", at: changedAt);
        server.Down = false;
        Assert.That(replica.Flush(server.Send, 500, 30000, At.AddMinutes(1)), Is.EqualTo(1));
        Assert.That(server.Rows["banner/a"].Value, Is.EqualTo("\"theirs\""), "the newer online value stands");
        Assert.That(replica.Value("banner/a"), Is.EqualTo("\"theirs\""));
        Assert.That(replica.Outbox, Is.Empty);
        var refusal = refusals.Single();
        Assert.That(refusal.Op.Key, Is.EqualTo("banner/a"));
        Assert.That(refusal.Text, Is.EqualTo($"not applied: changed on laptop at {changedAt.ToLocalTime():HH:mm}"));
        var toast = MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.NotAppliedToast(refusal);
        Assert.That(toast.Title, Does.Contain("banner/a").And.Contain("laptop"));
    }

    [Test]
    public void The_offline_badge_turns_on_when_the_store_cant_be_reached_and_off_when_it_can()
    {
        var server = new FakeStore { Down = true };
        var replica = new MeshUiReplica(null);
        var flips = new List<bool>();
        replica.OfflineChanged += (_, offline) => flips.Add(offline);
        replica.Edit("banner/a", "1");
        replica.Flush(server.Send, 500, 30000, At);
        Assert.That(replica.Offline, Is.True);
        Assert.That(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.MeshUiOfflineLine(replica.Offline), Does.StartWith("Shared UI offline"));
        replica.Edit("banner/b", "2");
        Assert.That(replica.Pending("banner/b")!.Replay, Is.True, "an edit made while offline replays");
        server.Down = false;
        Assert.That(replica.Flush(server.Send, 500, 30000, At.AddMinutes(1)), Is.EqualTo(2));
        Assert.That(replica.Offline, Is.False);
        Assert.That(MindAttic.Orchestrator.Wpf.ViewModels.MainViewModel.MeshUiOfflineLine(replica.Offline), Is.Empty);
        replica.SetOffline(true);
        replica.SetOffline(true);
        replica.SetOffline(false);
        Assert.That(flips, Is.EqualTo(new[] { true, false, true, false }), "raised once per flip");
    }
}

/// <summary>M.ORCH-T3020, in a throwaway database: a replica catches up from the store with a snapshot first, then deltas, and
/// takes a snapshot again after the restore epoch is bumped.</summary>
[Category("Mesh")]
public sealed class MeshUiReplicaCatchUpTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => config = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    [Test]
    public void CatchUp_reads_a_snapshot_then_only_newer_rows_and_a_snapshot_after_a_restore()
    {
        var state = new MeshUiState(config!);
        state.Set("banner/a", "1", Guid.NewGuid());
        var replica = new MeshUiReplica(null);
        var first = replica.CatchUp(state);
        Assert.That(first.Select(c => c.Key), Is.EqualTo(new[] { "banner/a" }));
        var b = state.Set("banner/b", "2", Guid.NewGuid());
        Assert.That(replica.CatchUp(state).Select(c => c.Key), Is.EqualTo(new[] { "banner/b" }));
        Assert.That(replica.Watermark, Is.EqualTo(b.Rev));
        Assert.That(replica.CatchUp(state), Is.Empty);
        new MeshClaims(config!, 10, 30).BumpEpoch();
        Assert.That(replica.CatchUp(state), Is.Empty, "the snapshot after the restore holds the same values");
        Assert.That(replica.Epoch, Is.EqualTo(state.Epoch()));
    }
}
