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
        Assert.Throws<SqlException>(() => Set("x/" + Guid.NewGuid(), "1", Guid.NewGuid(), "merge"));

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
