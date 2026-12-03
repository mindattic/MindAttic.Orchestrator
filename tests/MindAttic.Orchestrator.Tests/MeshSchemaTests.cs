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
        var connection = new SqlConnection(config!.ConnectionString);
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
}
