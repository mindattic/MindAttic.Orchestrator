using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3018: schema version 10 carries the shared UI state, made after the caller functions it uses.</summary>
public sealed class MeshUiSchemaScriptTests
{
    [Test]
    public void Version_10_is_the_ui_state_version() =>
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshUiState.SchemaVersion));

    [Test]
    public void Script_makes_every_ui_object_after_the_caller_functions()
    {
        var script = MeshSchema.Script;
        var caller = script.IndexOf("CREATE FUNCTION dbo.mesh_caller()", StringComparison.Ordinal);
        foreach (var name in new[] { "dbo.mesh_ui_rev", "dbo.mesh_ui_state (", "dbo.mesh_ui_ops_seen (", "dbo.mesh_ui_state_set_by", "dbo.mesh_ui_set" })
            Assert.That(script.IndexOf(name, StringComparison.Ordinal), Is.GreaterThan(caller), name);
    }
}

/// <summary>M.ORCH-T3018, in a throwaway MindAttic.Mesh.Test.&lt;guid&gt; database: the version 10 objects are made idempotently, and
/// <c>mesh_ui_set</c> applies, recognises a retried op, refuses an <c>if-unchanged</c> write over a newer row, and stamps
/// <c>set_by</c> with the caller's machine even when a node with data rights writes the column itself.</summary>
[Category("Mesh")]
public sealed class MeshUiSchemaTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        config = MeshTestDb.Create("alpha", out database!);
        MeshTestDb.Exec(config, MeshSchema.Script);
        MeshTestDb.Exec(config, """
            CREATE USER mesh_node WITHOUT LOGIN;
            ALTER ROLE db_datareader ADD MEMBER mesh_node;
            ALTER ROLE db_datawriter ADD MEMBER mesh_node;
            GRANT EXECUTE TO mesh_node;
            """);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    private SqlConnection Open(bool asNode = false)
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(config!.ConnectionString) { Pooling = !asNode }.ConnectionString);
        connection.Open();
        if (asNode)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "EXECUTE AS USER = N'mesh_node';";
            command.ExecuteNonQuery();
        }
        return connection;
    }

    private sealed record Answer(string Status, long Rev, string? Value, bool? Deleted, long? RowRev, string? SetBy);

    private Answer Set(string k, string? v, Guid op, string mode = "lww", long? baseRev = null, bool deleted = false, bool asNode = false)
    {
        using var connection = Open(asNode);
        using var command = connection.CreateCommand();
        command.CommandText = "EXEC dbo.mesh_ui_set @scope = N'owner', @k = @k, @v = @v, @deleted = @d, @op_id = @op, @base_rev = @b, @mode = @m;";
        command.Parameters.AddWithValue("@k", k);
        command.Parameters.AddWithValue("@v", (object?)v ?? DBNull.Value);
        command.Parameters.AddWithValue("@d", deleted);
        command.Parameters.AddWithValue("@op", op);
        command.Parameters.AddWithValue("@b", (object?)baseRev ?? DBNull.Value);
        command.Parameters.AddWithValue("@m", mode);
        using var reader = command.ExecuteReader();
        Assert.That(reader.Read(), Is.True, "mesh_ui_set answers one row");
        return new(reader.GetString(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetInt64(4), reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    private string Scalar(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar()) ?? "";
    }

    [Test]
    public void Script_runs_again_and_keeps_every_object()
    {
        MeshTestDb.Exec(config!, MeshSchema.Script);
        Assert.That(Scalar("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.mesh_ui_rev', N'SO') IS NOT NULL AND OBJECT_ID(N'dbo.mesh_ui_state') IS NOT NULL
                AND OBJECT_ID(N'dbo.mesh_ui_ops_seen') IS NOT NULL AND OBJECT_ID(N'dbo.mesh_ui_state_set_by') IS NOT NULL
                AND OBJECT_ID(N'dbo.mesh_ui_set') IS NOT NULL THEN 1 ELSE 0 END;
            """), Is.EqualTo("1"));
        Assert.That(Scalar("SELECT MAX(version) FROM dbo.mesh_schema;"), Is.EqualTo(MeshSchema.Version.ToString()));
    }

    [Test]
    public void A_write_takes_a_higher_revision_each_time_and_the_later_write_wins()
    {
        var k = "sidebar/expand/" + Guid.NewGuid();
        var first = Set(k, "true", Guid.NewGuid());
        var second = Set(k, "false", Guid.NewGuid());
        Assert.That(first.Status, Is.EqualTo("applied"));
        Assert.That(second.Status, Is.EqualTo("applied"));
        Assert.That(second.Rev, Is.GreaterThan(first.Rev));
        Assert.That(second.Value, Is.EqualTo("false"));
        Assert.That(second.RowRev, Is.EqualTo(second.Rev));
    }

    [Test]
    public void A_retried_op_returns_its_first_revision_even_after_a_later_write()
    {
        var k = "tab/" + Guid.NewGuid() + "/name";
        var op = Guid.NewGuid();
        var first = Set(k, "\"one\"", op);
        var retry = Set(k, "\"one\"", op);
        Assert.That(retry.Status, Is.EqualTo("duplicate"));
        Assert.That(retry.Rev, Is.EqualTo(first.Rev));
        var later = Set(k, "\"two\"", Guid.NewGuid());
        var lateRetry = Set(k, "\"one\"", op);
        Assert.That(lateRetry.Status, Is.EqualTo("duplicate"), "recognised from mesh_ui_ops_seen");
        Assert.That(lateRetry.Rev, Is.EqualTo(first.Rev));
        Assert.That(lateRetry.Value, Is.EqualTo("\"two\""), "the retry changed nothing");
        Assert.That(lateRetry.RowRev, Is.EqualTo(later.Rev));
    }

    [Test]
    public void If_unchanged_writes_only_when_nobody_changed_the_field_since_the_writer_saw_it()
    {
        var k = "login/" + Guid.NewGuid() + "/lock";
        var fresh = Set(k, "{}", Guid.NewGuid(), "if-unchanged", 0);
        Assert.That(fresh.Status, Is.EqualTo("applied"), "a missing row is unchanged since anything");
        var seen = fresh.Rev;
        var other = Set(k, "{\"a\":1}", Guid.NewGuid());
        var stale = Set(k, "{\"b\":2}", Guid.NewGuid(), "if-unchanged", seen);
        Assert.That(stale.Status, Is.EqualTo("conflict"));
        Assert.That(stale.Rev, Is.EqualTo(other.Rev));
        Assert.That(stale.Value, Is.EqualTo("{\"a\":1}"));
        var current = Set(k, "{\"c\":3}", Guid.NewGuid(), "if-unchanged", other.Rev);
        Assert.That(current.Status, Is.EqualTo("applied"));
    }

    [Test]
    public void A_delete_leaves_a_tombstone_with_its_revision()
    {
        var k = "banner/" + Guid.NewGuid();
        Set(k, "\"hi\"", Guid.NewGuid());
        var gone = Set(k, "\"ignored\"", Guid.NewGuid(), deleted: true);
        Assert.That(gone.Status, Is.EqualTo("applied"));
        Assert.That(gone.Deleted, Is.True);
        Assert.That(gone.Value, Is.Null);
        Assert.That(gone.RowRev, Is.EqualTo(gone.Rev));
    }

    [Test]
    public void An_unknown_mode_is_refused() =>
        Assert.Throws<SqlException>(() => Set("banner/" + Guid.NewGuid(), "1", Guid.NewGuid(), "merge"));

    [Test]
    public void A_node_with_data_rights_writes_through_the_procedure_and_cannot_forge_set_by()
    {
        var login = Scalar("SELECT ORIGINAL_LOGIN();");
        var machine = login.StartsWith("mesh_", StringComparison.Ordinal) ? login[5..] : login;
        var k = "group/" + Guid.NewGuid() + "/name";
        var written = Set(k, "\"g\"", Guid.NewGuid(), asNode: true);
        Assert.That(written.Status, Is.EqualTo("applied"));
        Assert.That(written.SetBy, Is.EqualTo(machine[..Math.Min(64, machine.Length)]));
        using (var connection = Open(asNode: true))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE dbo.mesh_ui_state SET set_by = N'someone-else' WHERE scope = N'owner' AND k = @k;";
            command.Parameters.AddWithValue("@k", k);
            command.ExecuteNonQuery();
        }
        Assert.That(Scalar($"SELECT set_by FROM dbo.mesh_ui_state WHERE scope = N'owner' AND k = N'{k}';"), Is.EqualTo(written.SetBy));
    }
}

/// <summary>M.ORCH-T3019: the keep-the-higher-revision rule makes replicas converge whatever order, duplicates or path rows take.</summary>
public sealed class MeshUiApplyTests
{
    private static MeshUiState.Row Row(string key, long rev, string? value = "1", bool deleted = false) =>
        new(MeshUiState.OwnerScope, key, value, deleted, rev, Guid.NewGuid(), "rig", null, DateTime.UtcNow);

    private static Dictionary<string, MeshUiState.Row> Fold(IEnumerable<MeshUiState.Row> rows)
    {
        var replica = new Dictionary<string, MeshUiState.Row>(StringComparer.Ordinal);
        foreach (var row in rows) MeshUiState.Apply(replica, row);
        return replica;
    }

    private static List<MeshUiState.Row> History(Random random, int writes, int keys) =>
        Enumerable.Range(1, writes).Select(rev => Row("k" + random.Next(keys), rev, "\"v" + rev + "\"", random.Next(5) == 0)).ToList();

    private static string Describe(Dictionary<string, MeshUiState.Row> replica) =>
        string.Join(";", replica.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value.Rev}:{p.Value.Value}:{p.Value.Deleted}"));

    [Test]
    public void A_higher_revision_replaces_and_a_lower_or_equal_one_is_ignored()
    {
        var replica = new Dictionary<string, MeshUiState.Row>();
        Assert.That(MeshUiState.Apply(replica, Row("banner/a", 5, "\"five\"")), Is.True);
        Assert.That(MeshUiState.Apply(replica, Row("banner/a", 3, "\"three\"")), Is.False);
        Assert.That(MeshUiState.Apply(replica, Row("banner/a", 5, "\"again\"")), Is.False);
        Assert.That(MeshUiState.Apply(replica, Row("banner/a", 9, null, deleted: true)), Is.True);
        Assert.That(replica["banner/a"].Deleted, Is.True, "a tombstone is kept with its revision");
        Assert.That(MeshUiState.Apply(replica, Row("banner/a", 7, "\"late\"")), Is.False, "an older write never resurrects a deleted key");
    }

    [Test]
    public void Shuffled_and_duplicated_deliveries_converge_on_the_same_state([Range(1, 20)] int seed)
    {
        var random = new Random(seed);
        var history = History(random, 200, 12);
        var expected = Describe(Fold(history));
        var shuffled = history.Concat(history.Where(_ => random.Next(2) == 0)).OrderBy(_ => random.Next()).ToList();
        Assert.That(Describe(Fold(shuffled)), Is.EqualTo(expected));
    }

    [Test]
    public void Dropped_rows_are_filled_by_a_catch_up_from_the_store([Range(1, 20)] int seed)
    {
        var random = new Random(seed);
        var history = History(random, 200, 12);
        var store = Fold(history);
        var replica = Fold(history.Where(_ => random.Next(3) != 0).OrderBy(_ => random.Next()));
        foreach (var row in store.Values.OrderBy(_ => random.Next())) MeshUiState.Apply(replica, row);
        Assert.That(Describe(replica), Is.EqualTo(Describe(store)), "the store's rows bring any replica to the same state");
    }

    [Test]
    public void Two_replicas_fed_the_same_rows_by_different_paths_agree([Range(1, 10)] int seed)
    {
        var random = new Random(seed);
        var history = History(random, 120, 6);
        var pushed = Fold(history.OrderBy(_ => random.Next()));
        var polled = Fold(history.Chunk(17).Reverse().SelectMany(c => c));
        Assert.That(Describe(pushed), Is.EqualTo(Describe(polled)));
    }
}

/// <summary>M.ORCH-T3019, in a throwaway database: the core store writes, retries, conflicts, reads deltas and snapshots, and turns
/// a delta into a snapshot when the restore epoch changes or the watermark is past anything the store holds.</summary>
[Category("Mesh")]
public sealed class MeshUiStateStoreTests
{
    private MeshConfig? config;
    private string? database;
    private MeshUiState store = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        config = MeshTestDb.Create("alpha", out database!);
        store = new MeshUiState(config);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    private static string Scope() => "t" + Guid.NewGuid().ToString("N")[..12];

    [Test]
    public void Set_retry_and_delete_answer_as_the_procedure_does()
    {
        var scope = Scope();
        var op = Guid.NewGuid();
        var first = store.Set("sidebar/expand/a|b", "true", op, "ryan@example", scope);
        Assert.That(first.Status, Is.EqualTo(MeshUiState.Status.Applied));
        Assert.That(first.Current!.Value, Is.EqualTo("true"));
        Assert.That(first.Current.SetByUser, Is.EqualTo("ryan@example"));
        Assert.That(store.Set("sidebar/expand/a|b", "true", op, scope: scope).Status, Is.EqualTo(MeshUiState.Status.Duplicate));
        var gone = store.Delete("sidebar/expand/a|b", Guid.NewGuid(), scope: scope);
        Assert.That(gone.Current!.Deleted, Is.True);
        Assert.That(gone.Rev, Is.GreaterThan(first.Rev));
    }

    [Test]
    public void SetIfUnchanged_keeps_a_newer_online_value()
    {
        var scope = Scope();
        var seen = store.Set("tab/s1/name", "\"one\"", Guid.NewGuid(), scope: scope).Rev;
        var online = store.Set("tab/s1/name", "\"two\"", Guid.NewGuid(), scope: scope);
        var replay = store.SetIfUnchanged("tab/s1/name", "\"offline\"", seen, Guid.NewGuid(), scope: scope);
        Assert.That(replay.Status, Is.EqualTo(MeshUiState.Status.Conflict));
        Assert.That(replay.Current!.Value, Is.EqualTo("\"two\""));
        Assert.That(replay.Rev, Is.EqualTo(online.Rev));
        Assert.That(store.SetIfUnchanged("tab/s2/name", "\"new\"", 0, Guid.NewGuid(), scope: scope).Status, Is.EqualTo(MeshUiState.Status.Applied));
    }

    [Test]
    public void Since_returns_only_newer_rows_in_order_and_a_snapshot_returns_all()
    {
        var scope = Scope();
        store.Set("banner/a", "1", Guid.NewGuid(), scope: scope);
        var b = store.Set("banner/b", "2", Guid.NewGuid(), scope: scope);
        var c = store.Set("banner/a", "3", Guid.NewGuid(), scope: scope);
        var epoch = store.Epoch();
        var delta = store.Since(epoch, b.Rev, scope);
        Assert.That(delta.IsSnapshot, Is.False);
        Assert.That(delta.Rows.Select(r => (r.Key, r.Value)), Is.EqualTo(new[] { ("banner/a", (string?)"3") }));
        Assert.That(delta.To, Is.EqualTo(c.Rev));
        var nothing = store.Since(epoch, c.Rev, scope);
        Assert.That(nothing.Rows, Is.Empty);
        Assert.That(nothing.To, Is.EqualTo(c.Rev));
        var snapshot = store.Snapshot(scope);
        Assert.That(snapshot.IsSnapshot, Is.True);
        Assert.That(snapshot.Rows.Select(r => (r.Key, r.Rev)), Is.EquivalentTo(new[] { ("banner/a", c.Rev), ("banner/b", b.Rev) }));
    }

    [Test]
    public void A_watermark_past_the_store_or_from_another_epoch_gets_a_snapshot()
    {
        var scope = Scope();
        var row = store.Set("banner/x", "1", Guid.NewGuid(), scope: scope);
        var epoch = store.Epoch();
        Assert.That(store.Since(epoch, row.Rev + 1_000_000, scope).IsSnapshot, Is.True, "a watermark the store never reached");
        new MeshClaims(config!, 10, 30).BumpEpoch();
        var after = store.Since(epoch, row.Rev, scope);
        Assert.That(after.IsSnapshot, Is.True);
        Assert.That(after.Epoch, Is.EqualTo(epoch + 1));
        Assert.That(after.Rows.Select(r => r.Key), Is.EqualTo(new[] { "banner/x" }));
    }
}
