using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5667: a spoke's reads of the organization tables come from the hub's snapshot. The mesh config names a SQL
/// Server that isn't there, so a read that opened SQL would fail.</summary>
public sealed class SpokeOrgReadTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
    private string dir = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Directory.CreateTempSubdirectory("spoke-org-").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "spoke"));
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private OrchestratorDb Store(string machine) => new(Path.Combine(dir, machine, "orchestrator.db"));

    private OrchestratorDb Spoke(Func<JsonNode?> answer) => new(Path.Combine(dir, "spoke", "orchestrator.db"))
    {
        TestMesh = new MeshConfig("Server=tcp:127.0.0.1,1;Database=none;Connect Timeout=1;Encrypt=false", "spoke"),
        TestHub = new HubMeshStore((_, _, _) => Task.FromResult(answer()), MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "hub" }),
    };

    /// <summary>The hub's answer, its rows read from a store's own tables as the hub reads its.</summary>
    private static JsonNode Answer(OrchestratorDb hub, bool agents = true)
    {
        using var connection = hub.OpenData();
        List<JsonObject> Rows(string table, string order) => Sql.Read(connection, null, $"SELECT * FROM {table} ORDER BY {order};", MeshOrgSnapshot.Row);
        var snapshot = new MeshOrgSnapshot(agents ? MeshSchema.Version : MeshOrgTables.AgentsVersion - 1, Rows("members", "email"), Rows("organizations", "id"),
            Rows("org_members", "provider, login"), agents ? Rows("agents", "id") : null,
            [new JsonObject { ["machine"] = "hub", ["protocol"] = 3L, ["version"] = null }]);
        return JsonNode.Parse(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;
    }

    private OrchestratorDb Hub()
    {
        var hub = Store("hub");
        MemberRoster.Add(hub, "ann@example.com", "Ann O'Hara", "owner", "premium", null, Now.AddMilliseconds(123), "ann");
        MemberRoster.Add(hub, "bob@example.com", null, "member", "standard", "pending", Now);
        MemberRoster.Set(hub, "bob@example.com", null, null, null, null, Now, seat: false);
        hub.SaveOrg(new Organization("sales", "Sales", 2));
        hub.SetMember(new OrgMember("sales", "Ann", "ann@example.com"));
        return hub;
    }

    [Test]
    public void The_members_orgs_and_agents_are_the_hubs()
    {
        var hub = Hub();
        var agent = new AgentBook(hub).New("reviewer", "ann@example.com", Now, unit: "M.ORCH-T1");
        new AgentBook(hub).New("builder", "bob@example.com", Now.AddMinutes(1));
        var answer = Answer(hub);
        var spoke = Spoke(() => answer.DeepClone());

        Assert.That(MemberRoster.Load(spoke), Is.EqualTo(MemberRoster.Load(hub)));
        Assert.That(spoke.LoadOrgs().Orgs, Is.EqualTo(hub.LoadOrgs().Orgs));
        Assert.That(spoke.LoadOrgs().Members, Is.EquivalentTo(hub.LoadOrgs().Members));
        Assert.That(new AgentBook(spoke).All(), Is.EqualTo(new AgentBook(hub).All()));
        Assert.That(new AgentBook(spoke).Find(agent.Id.ToUpperInvariant()), Is.EqualTo(agent));
        Assert.That(new AgentBook(spoke).Find("agt-0000000000000000"), Is.Null);
    }

    [Test]
    public void The_agents_are_the_machines_own_while_the_hub_shares_none()
    {
        var own = new AgentBook(Store("spoke")).New("reviewer", "ann@example.com", Now);
        var answer = Answer(Hub(), agents: false);
        var spoke = Spoke(() => answer.DeepClone());
        Assert.That(new AgentBook(spoke).All(), Is.EqualTo(new[] { own }));
        Assert.That(new AgentBook(spoke).Find(own.Id), Is.EqualTo(own));
    }

    [Test]
    public void The_dump_holds_the_rows_the_sql_dump_does()
    {
        var hub = Hub();
        var answer = Answer(hub);
        var spoke = Spoke(() => answer.DeepClone());
        Assert.That(spoke.WriteSharedDump(), Is.True);
        var dump = File.ReadAllText(spoke.DumpPath);
        static string Section(string text, string table)
        {
            var at = text.IndexOf($"\n-- {table}\n", StringComparison.Ordinal);
            var end = text.IndexOf("\n-- ", at + 1, StringComparison.Ordinal);
            return end < 0 ? text[at..] : text[at..end];
        }
        foreach (var table in new[] { "members", "organizations", "org_members", "agents" })
            Assert.That(Section(dump, table), Is.EqualTo(Section(hub.Dump(), table)), table);
        Assert.That(Section(dump, "mesh_members"), Is.EqualTo("\n-- mesh_members\nINSERT INTO mesh_members (machine, protocol, version) VALUES ('hub', 3, NULL);\n"));
    }

    [Test]
    public void A_hub_that_cannot_answer_is_a_store_error_from_every_read()
    {
        OrchestratorDb[] spokes =
        [
            Spoke(() => throw new IOException("the link dropped")),
            Spoke(() => throw new PeerRpcException(-32601, "no such method")),
            Spoke(() => new JsonObject { ["members"] = "none" }),
        ];
        foreach (var spoke in spokes)
        {
            Assert.Throws<MeshStoreException>(() => MemberRoster.Load(spoke));
            Assert.Throws<MeshStoreException>(() => spoke.LoadOrgs());
            Assert.Throws<MeshStoreException>(() => new AgentBook(spoke).All());
            Assert.Throws<MeshStoreException>(() => new AgentBook(spoke).Find("agt-0000000000000000"));
            Assert.Throws<MeshStoreException>(() => spoke.WriteSharedDump());
            Assert.That(File.Exists(spoke.DumpPath), Is.False);
            Assert.That(spoke.TryLoadOrgs().HasOrgs, Is.False);
        }
    }
}
