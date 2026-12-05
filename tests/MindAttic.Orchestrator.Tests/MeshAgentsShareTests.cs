using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3046: schema 11 adds the shared <c>agents</c> table after version 10's steps.</summary>
public sealed class MeshAgentsSchemaTests
{
    [Test]
    public void Version_11_is_the_agents_version() =>
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshOrgTables.AgentsVersion));

    [Test]
    public void The_agents_step_comes_after_the_ui_state_step()
    {
        var agents = MeshSchema.Script.IndexOf("CREATE TABLE dbo.agents", StringComparison.Ordinal);
        Assert.That(agents, Is.GreaterThan(MeshSchema.Script.IndexOf("mesh_ui_set", StringComparison.Ordinal)));
        Assert.That(agents, Is.LessThan(MeshSchema.Script.IndexOf("dbo.mesh_schema", StringComparison.Ordinal)));
    }
}

/// <summary>M.ORCH-T3046, in a throwaway database left at schema 10 (no <c>agents</c> table): the first open brings it to 11,
/// each machine's own agents are copied in once, and an agent made on one node lists on the other. Each machine is a scratch
/// SQLite file of its own.</summary>
[Category("Mesh")]
public sealed class MeshAgentsShareTests
{
    private MeshConfig? config;
    private string? database;
    private string dir = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        config = MeshTestDb.Create("alpha", out database!);
        MeshTestDb.Exec(config, MeshSchema.Script);
        MeshTestDb.Exec(config, "DROP TABLE dbo.agents; UPDATE dbo.mesh_schema SET version = 10;");
        dir = Path.Combine(Path.GetTempPath(), "mesh-agents-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        MeshTestDb.Drop(config, database);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private string Machine(string name) => Path.Combine(dir, name, "orchestrator.db");

    private OrchestratorDb Joined(string machine) => new(Machine(machine)) { TestMesh = config! with { Machine = machine } };

    private string Scalar(string sql)
    {
        using var connection = new SqlConnection(config!.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar()) ?? "";
    }

    [Test]
    public void A_version_10_database_gets_the_agents_table_and_each_machines_agents_once()
    {
        var before = new AgentBook(new OrchestratorDb(Machine("rig"))).New("reviewer", "rig@example.com", DateTime.UtcNow);
        var rig = new AgentBook(Joined("rig"));
        Assert.That(rig.All().Select(a => a.Id), Does.Contain(before.Id));
        Assert.That(Scalar("SELECT MAX(version) FROM dbo.mesh_schema;"), Is.EqualTo(MeshSchema.Version.ToString()));
        Assert.That(Scalar("SELECT CASE WHEN OBJECT_ID(N'dbo.agents') IS NULL THEN 0 ELSE 1 END;"), Is.EqualTo("1"));
        Assert.That(Scalar($"SELECT COUNT(*) FROM dbo.mesh_state WHERE name = N'{MeshOrgTables.AgentsSeededName("rig")}';"), Is.EqualTo("1"));

        MeshTestDb.Exec(config!, $"DELETE dbo.agents WHERE id = N'{before.Id}';");
        Assert.That(new AgentBook(Joined("rig")).Find(before.Id), Is.Null, "copied once, not again");
    }

    [Test]
    public void An_agent_made_on_one_node_lists_on_the_other()
    {
        var laptop = Joined("laptop");
        var made = new AgentBook(laptop).New("builder", "laptop@example.com", DateTime.UtcNow);
        var desk = new AgentBook(Joined("desk"));
        Assert.That(desk.All().Select(a => a.Id), Does.Contain(made.Id));

        Assert.That(desk.SetState(made.Id, AgentBook.Paused, DateTime.UtcNow).Problem, Is.Null);
        Assert.That(new AgentBook(laptop).Find(made.Id)!.State, Is.EqualTo(AgentBook.Paused));
        Assert.That(new AgentBook(new OrchestratorDb(Machine("laptop"))).Find(made.Id), Is.Null, "the machine's own store isn't written in a mesh");
        Assert.That(File.ReadAllText(laptop.DumpPath), Does.Contain("\n-- agents\n").And.Contain(made.Id), "the shared dump holds the agents");
    }
}
