using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2716: the agent directory, mesh mail and database registry tables, their owner triggers, and the keeper.</summary>
public sealed class MeshAgentsTests
{
    [Test]
    public void Schema_version_is_bumped_for_the_three_tables()
    {
        Assert.That(MeshSchema.Version, Is.GreaterThanOrEqualTo(MeshAgents.SchemaVersion));
        Assert.That(MeshSchema.Script.TrimEnd(), Does.EndWith($"VALUES ({MeshSchema.Version}); END');"));
    }

    [TestCase("dbo.mesh_agents")]
    [TestCase("PK_mesh_agents PRIMARY KEY (machine, session_id)")]
    [TestCase("dbo.mesh_mail")]
    [TestCase("IX_mesh_mail_undelivered")]
    [TestCase("dbo.mesh_databases")]
    [TestCase("mesh_agents_owner")]
    [TestCase("mesh_mail_owner")]
    [TestCase("mesh_databases_owner")]
    public void Script_makes(string part) => Assert.That(MeshSchema.Script, Does.Contain(part));

    [Test]
    public void Owner_triggers_guard_each_table_by_its_own_machine_column()
    {
        Assert.That(MeshOwners.Schema, Does.Contain("dbo.mesh_agents_owner ON dbo.mesh_agents AFTER INSERT, UPDATE, DELETE"));
        Assert.That(MeshOwners.Schema, Does.Contain("dbo.mesh_databases_owner ON dbo.mesh_databases AFTER INSERT, UPDATE, DELETE"));
        Assert.That(MeshOwners.Schema, Does.Contain("UPPER(N''mesh_'' + host_machine) <> @me"));
        Assert.That(MeshOwners.Schema, Does.Contain("UPPER(N''mesh_'' + from_machine) <> @me"));
        Assert.That(MeshOwners.Schema, Does.Contain("OR UPDATE(body)"));
    }

    [Test]
    public void Older_tables_keep_their_trigger_text()
    {
        Assert.That(MeshOwners.Schema, Does.Contain("dbo.mesh_logins_owner ON dbo.mesh_logins AFTER INSERT, UPDATE AS"));
        Assert.That(MeshOwners.Schema, Does.Not.Contain("mesh_logins AFTER INSERT, UPDATE, DELETE"));
    }

    [Test]
    public void Marking_mail_delivered_only_changes_an_undelivered_row()
    {
        Assert.That(MeshMail.MarkDeliveredSql, Does.Contain("delivered_at IS NULL"));
        Assert.That(MeshMail.MarkDeliveredSql, Does.Contain("to_machine = @me"));
        Assert.That(MeshMail.MarkReadSql, Does.Contain("read_at IS NULL"));
        Assert.That(MeshMail.UndeliveredSql, Does.Contain("delivered_at IS NULL"));
    }

    [Test]
    public void Ended_names_published_sessions_no_live_cli_runs()
    {
        var live = new[] { Cli("s-1"), Cli("S-2") };
        Assert.That(MeshAgents.Ended(["s-1", "s-2", "s-3"], live), Is.EqualTo(new[] { "s-3" }));
    }

    [Test]
    public void From_takes_one_row_per_session_with_its_process()
    {
        var rows = MeshAgents.From(
            [new LiveCli(10, "AGT-ABC", "s-1", "Me@Example.com", @"D:\Work\Repo", true, DateTime.UtcNow),
             new LiveCli(11, "agt-abc", "s-1", null, null, false, DateTime.UtcNow)],
            pid => ("claude", new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc)));
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0], Is.EqualTo(new MeshAgents.Local("s-1", "agt-abc", 10, "claude", "Repo", "me@example.com",
            new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc))));
    }

    [Test]
    public void Keeper_upserts_the_live_and_deletes_the_ended()
    {
        var store = new FakeStore(ready: true, sessions: ["s-1", "s-gone"]);
        var keeper = new MeshAgents.Keeper(_ => store, () => [Cli("s-1"), Cli("s-new")]);
        keeper.Pass(store);
        Assert.That(store.Deleted, Is.Empty, "the first pass learns which rows are there");
        store.Upserted.Clear();
        keeper.Pass(store);
        Assert.That(store.Upserted.Select(l => l.SessionId), Is.EqualTo(new[] { "s-1", "s-new" }));
        Assert.That(store.Deleted, Is.EqualTo(new[] { "s-gone" }));
    }

    [Test]
    public void Keeper_on_an_older_schema_writes_nothing_and_says_so_once()
    {
        var store = new FakeStore(ready: false, sessions: ["s-1"]);
        var keeper = new MeshAgents.Keeper(_ => store, () => [Cli("s-2")]);
        var settings = new OrchestratorSettings { MeshAgentPublishSeconds = 5 };
        var first = keeper.Tick(settings, DateTime.UtcNow);
        keeper.Wait();
        var said = first.Concat(keeper.Tick(settings, DateTime.UtcNow)).ToList();
        keeper.Wait();
        keeper.Pass(store);
        said.AddRange(keeper.Tick(settings, DateTime.UtcNow.AddHours(1)));
        keeper.Wait();
        said.AddRange(keeper.Tick(settings, DateTime.UtcNow.AddHours(1)));
        Assert.That(said.Select(s => s.Line), Is.EqualTo(new[] { MeshAgents.Keeper.WaitNotice }));
        Assert.That(MeshAgents.Keeper.WaitNotice, Does.Contain($"v{MeshAgents.SchemaVersion}"));
        Assert.That(store.Upserted, Is.Empty);
        Assert.That(store.Deleted, Is.Empty);
    }

    private static MeshAgents.Local Cli(string session) => new(session, "agt-0000", 1, "claude", "Repo", null, null);

    private sealed class FakeStore(bool ready, IReadOnlyList<string> sessions) : MeshAgents.IStore
    {
        public List<MeshAgents.Local> Upserted { get; } = [];
        public List<string> Deleted { get; } = [];

        public IReadOnlyList<string>? Publish(IReadOnlyList<MeshAgents.Local> live, IReadOnlyList<string> ended)
        {
            if (!ready) return null;
            Upserted.AddRange(live);
            Deleted.AddRange(ended);
            return [.. sessions.Union(live.Select(l => l.SessionId)).Except(ended)];
        }
    }
}
