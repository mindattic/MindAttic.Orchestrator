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
