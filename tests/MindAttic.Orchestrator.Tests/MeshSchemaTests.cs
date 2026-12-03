using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2604: node logins hold data rights only; the schema comes from the owner step.</summary>
public sealed class MeshSchemaRefusalTests
{
    [Test]
    public void Current_schema_needs_nothing_from_any_login() =>
        Assert.That(MeshSchema.Refusal(new(MeshSchema.Version, CanChange: false, DbOwner: false)), Is.Null);

    [Test]
    public void Behind_schema_is_brought_up_by_a_login_that_may_change_it() =>
        Assert.That(MeshSchema.Refusal(new(0, CanChange: true, DbOwner: true)), Is.Null);

    [Test]
    public void Behind_schema_with_data_rights_only_names_the_owner_step() =>
        Assert.That(MeshSchema.Refusal(new(0, CanChange: false, DbOwner: false)), Does.Contain("setup-node.ps1").And.Contain("mesh schema --print"));

    [Test]
    public void A_schema_at_the_required_version_is_used_by_a_data_only_login_without_the_newer_features() =>
        Assert.That(MeshSchema.Refusal(new(MeshSchema.Required, CanChange: false, DbOwner: false)), Is.Null);

    [Test]
    public void Behind_says_nothing_for_a_database_never_asked() =>
        Assert.That(MeshSchema.Behind("never-asked:" + Guid.NewGuid()), Is.Null);

    [Test]
    public void Script_records_this_builds_version_last() =>
        Assert.That(MeshSchema.Script.TrimEnd(), Does.EndWith($"VALUES ({MeshSchema.Version}); END');"));
}

/// <summary>M.ORCH-T2604, in a throwaway MindAttic.Mesh.Test.&lt;guid&gt; database: the script is idempotent, and a user with
/// data rights only (as a node login now is) can't change the schema or drop a trigger, and is refused with the owner step
/// named when the schema is behind.</summary>
[Category("Mesh")]
public sealed class MeshSchemaTests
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
            DENY INSERT, UPDATE, DELETE ON dbo.mesh_schema TO mesh_node;
            """);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    private SqlConnection AsNode()
    {
        // Not pooled: a pooled connection that ran EXECUTE AS USER ... WITHOUT LOGIN is reset into the next caller of the same
        // string, and that reset fails ("the session is in the kill state") on the owner's Exec that follows.
        var connection = new SqlConnection(new SqlConnectionStringBuilder(config!.ConnectionString) { Pooling = false }.ConnectionString);
        connection.Open();
        Run(connection, "EXECUTE AS USER = N'mesh_node';");
        return connection;
    }

    private static void Run(SqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Test]
    public void Script_runs_again_without_error_and_keeps_the_version()
    {
        MeshTestDb.Exec(config!, MeshSchema.Script);
        using var connection = new SqlConnection(config!.ConnectionString);
        connection.Open();
        var state = MeshSchema.Read(connection);
        Assert.That(state.Version, Is.EqualTo(MeshSchema.Version));
        Assert.That(state.CanChange, Is.True, "the throwaway database's maker owns it");
    }

    [Test]
    public void A_node_with_data_rights_reads_a_current_schema_and_cannot_change_it()
    {
        using var connection = AsNode();
        var state = MeshSchema.Read(connection);
        Assert.That(state, Is.EqualTo(new MeshSchema.State(MeshSchema.Version, CanChange: false, DbOwner: false)));
        Assert.DoesNotThrow(() => MeshSchema.Ensure(connection, "current:" + Guid.NewGuid()));
        Assert.Throws<SqlException>(() => Run(connection, "DROP TRIGGER dbo.mesh_members_owner;"));
        Assert.Throws<SqlException>(() => Run(connection, "UPDATE dbo.mesh_schema SET version = 0;"));
    }

    [Test]
    public void A_node_with_data_rights_is_refused_a_schema_that_is_behind()
    {
        MeshTestDb.Exec(config!, "UPDATE dbo.mesh_schema SET version = 0;");
        try
        {
            using var connection = AsNode();
            var ex = Assert.Throws<MeshSchemaException>(() => MeshSchema.Ensure(connection, "behind:" + Guid.NewGuid()));
            Assert.That(ex!.Message, Does.Contain("setup-node.ps1"));
        }
        finally { MeshTestDb.Exec(config!, $"UPDATE dbo.mesh_schema SET version = {MeshSchema.Version};"); }
    }

    [Test]
    public void A_node_on_an_older_but_usable_schema_runs_with_a_notice_until_the_owner_step_updates_it()
    {
        MeshTestDb.Exec(config!, $"UPDATE dbo.mesh_schema SET version = {MeshSchema.Required};");
        var key = "older:" + Guid.NewGuid();
        try
        {
            using var connection = AsNode();
            Assert.DoesNotThrow(() => MeshSchema.Ensure(connection, key));
            Assert.That(MeshSchema.Has(key, MeshSchema.Required), Is.True);
            Assert.That(MeshSchema.Has(key, MeshStats.SchemaVersion), Is.False);
            Assert.That(MeshSchema.Behind(key), Does.Contain(MeshSchema.UpdateNotice));
        }
        finally { MeshTestDb.Exec(config!, $"UPDATE dbo.mesh_schema SET version = {MeshSchema.Version};"); }
        using var after = AsNode();
        MeshSchema.Ensure(after, key);
        Assert.That(MeshSchema.Has(key, MeshStats.SchemaVersion), Is.True, "asked again while behind, so the update is picked up");
        Assert.That(MeshSchema.Behind(key), Is.Null);
    }

    [Test]
    public void The_members_guard_is_made_again_with_display_name()
    {
        MeshTestDb.Exec(config!, MeshSchema.Script);
        using var connection = new SqlConnection(config!.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT OBJECT_DEFINITION(OBJECT_ID(N'dbo.mesh_members_owner')), OBJECT_ID(N'dbo.mesh_machine_stats_owner');";
        using var reader = command.ExecuteReader();
        reader.Read();
        Assert.That(reader.GetString(0), Does.Contain("display_name"));
        Assert.That(reader.IsDBNull(1), Is.False, "mesh_machine_stats has its own row-ownership trigger");
    }
}

/// <summary>M.ORCH-T2615, in a throwaway database: a machine publishes its display name and Resources, and every machine reads them.</summary>
[Category("Mesh")]
public sealed class MeshStatsTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        config = MeshTestDb.Create("alpha", out database!);
        MeshTestDb.Exec(config, MeshSchema.Script);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    [Test]
    public void Published_stats_read_back_and_are_replaced_in_place()
    {
        var stats = new MeshStats(config!);
        Assert.That(stats.Publish([new("C:", 10, 100, "System"), new("D:", 5, 50, null)], 4, 16), Is.True);
        Assert.That(stats.Publish([new("C:", 20, 100, "System")], 8, 16), Is.True);
        var row = stats.Read().Single();
        Assert.That(row.Machine, Is.EqualTo("alpha"));
        Assert.That(row.Drives, Is.EqualTo(new[] { new MeshStats.Drive("C:", 20, 100, "System") }));
        Assert.That((row.RamUsed, row.RamTotal), Is.EqualTo((8L, 16L)));
        Assert.That(row.AgeSeconds, Is.LessThan(60));
    }

    [Test]
    public void The_heartbeat_writes_this_machines_display_name()
    {
        new MeshClaims(config!, 10, 30).Heartbeat("1.2.3");
        Assert.That(new MeshMembers(config!).Find("alpha")!.DisplayName, Is.EqualTo(MeshMembers.HereDisplayName()));
    }

    [Test]
    public void Unreadable_drives_json_reads_as_none() =>
        Assert.That(MeshStats.Drives("not json"), Is.Empty);
}
