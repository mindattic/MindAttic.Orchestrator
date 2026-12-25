using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2580: the organization tables shared through the mesh connection, run against the real SQL Server this
/// machine's mesh config names (ignored when it has none), in a throwaway database made for the run and dropped after, never the
/// live MindAttic.Mesh. Each machine is a scratch SQLite file of its own.</summary>
[Category("Mesh")]
public sealed class MeshOrgTablesTests
{
    private MeshConfig config = null!;
    private string? throwaway;
    private string dir = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var c = MeshTestDb.TryCreate(out throwaway, out var why);
        if (c is null) Assert.Ignore(why);
        config = c!;
        dir = Path.Combine(Path.GetTempPath(), "mesh-org-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (throwaway is null) return;
        MeshTestDb.Drop(config, throwaway);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private string Machine(string name) => Path.Combine(dir, name, "orchestrator.db");

    private OrchestratorDb Joined(string machine) => new(Machine(machine)) { TestMesh = config with { Machine = machine } };

    [Test]
    public void FirstJoinCopiesEachMachinesRowsOnceAndSharesWritesAfter()
    {
        var now = DateTime.UtcNow;
        MemberRoster.Add(new OrchestratorDb(Machine("rig")), "shared@example.com", "Rig Name", MemberRoster.Roles[^1], MemberRoster.Tiers[^1], null, now);
        new OrchestratorDb(Machine("rig")).SaveOrg(new Organization("acme", "Acme", 1));
        MemberRoster.Add(new OrchestratorDb(Machine("laptop")), "shared@example.com", "Laptop Name", MemberRoster.Roles[^1], MemberRoster.Tiers[^1], null, now);
        MemberRoster.Add(new OrchestratorDb(Machine("laptop")), "laptop@example.com", "Only Laptop", MemberRoster.Roles[^1], MemberRoster.Tiers[^1], null, now);

        var rig = Joined("rig");
        Assert.That(MemberRoster.Load(rig).Select(m => m.Email), Is.EquivalentTo(new[] { "shared@example.com" }));
        Assert.That(rig.LoadOrgs().Orgs.Select(o => o.Id), Does.Contain("acme"));

        var laptop = Joined("laptop");
        var members = MemberRoster.Load(laptop);
        Assert.That(members.Select(m => m.Email), Is.EquivalentTo(new[] { "shared@example.com", "laptop@example.com" }));
        Assert.That(members.Single(m => m.Email == "shared@example.com").Name, Is.EqualTo("Rig Name"), "a row already shared is never overwritten");

        MemberRoster.Add(laptop, "added@example.com", "Added", MemberRoster.Roles[^1], MemberRoster.Tiers[^1], null, now);
        laptop.SetMember(new OrgMember("acme", "Added", "added@example.com"));
        Assert.That(MemberRoster.Load(rig).Select(m => m.Email), Does.Contain("added@example.com"));
        Assert.That(rig.LoadOrgs().Members.Any(m => m.Login == "added@example.com" && m.OrgId == "acme"), Is.True);
        Assert.That(MemberRoster.Load(new OrchestratorDb(Machine("rig"))).Select(m => m.Email), Does.Not.Contain("added@example.com"),
            "the machine's own store isn't written in a mesh");

        MemberRoster.Remove(new OrchestratorDb(Machine("laptop")), "laptop@example.com");
        Assert.That(MemberRoster.Load(Joined("laptop")).Select(m => m.Email), Does.Contain("laptop@example.com"), "copied once, not again");
    }

    /// <summary>M.ORCH-T5651: another node's writes, run on the hub, are checked against the shared rows there.</summary>
    [Test]
    public void TheHubRunsEachWriteWithItsChecks()
    {
        MeshOrgWrites.Written Run(string verb, string row) => MeshOrgWrites.Run(config with { Machine = "omni", Caller = "mesh_omni" }, verb, (JsonObject)JsonNode.Parse(row)!, DateTime.UtcNow);
        void Refused(string verb, string row, string why)
        {
            var e = Assert.Throws<MeshStoreException>(() => Run(verb, row))!;
            Assert.That(e.Reason, Is.EqualTo(MeshStoreException.Refused));
            Assert.That(e.Message, Does.Contain(why));
        }

        const string add = "{\"email\":\"hubbed@example.com\",\"name\":\"Hubbed One\",\"role\":\"member\",\"tier\":\"standard\"}";
        Assert.That(Run(MeshOrgWrites.MemberAdd, add).Row!["name"]!.GetValue<string>(), Is.EqualTo("Hubbed One"));
        Refused(MeshOrgWrites.MemberAdd, add, "already a member");
        Refused(MeshOrgWrites.MemberAdd, add.Replace("hubbed@", "other@"), "clashes");
        Assert.That(Run(MeshOrgWrites.MemberSet, "{\"email\":\"hubbed@example.com\",\"tier\":\"premium\"}").Changed, Is.True);
        Assert.That(Run(MeshOrgWrites.MemberSet, "{\"email\":\"hubbed@example.com\",\"tier\":\"premium\"}").Changed, Is.False);
        Refused(MeshOrgWrites.MemberSet, "{\"email\":\"nobody@example.com\"}", "isn't a member");

        const string place = "{\"orgId\":\"hubbed\",\"person\":\"Hubbed One\",\"login\":\"hubbed@example.com\"}";
        Refused(MeshOrgWrites.OrgMemberSet, place, "no org");
        Run(MeshOrgWrites.OrgSet, "{\"id\":\"hubbed\",\"name\":\"Hubbed\",\"position\":3}");
        Assert.That(Run(MeshOrgWrites.OrgMemberSet, place).Row!["org_id"]!.GetValue<string>(), Is.EqualTo("hubbed"));
        Assert.That(Run(MeshOrgWrites.OrgRemove, "{\"id\":\"hubbed\"}").Changed, Is.True);
        Assert.That(Run(MeshOrgWrites.OrgMemberRemove, "{\"login\":\"hubbed@example.com\"}").Changed, Is.True, "back in the default org, not deleted with its org");

        var agent = Run(MeshOrgWrites.AgentSet, "{\"role\":\"reviewer\",\"owner\":\"hubbed@example.com\"}").Row!["id"]!.GetValue<string>();
        Refused(MeshOrgWrites.AgentSet, $"{{\"id\":\"{agent}\",\"state\":\"idle\"}}", "isn't paused");
        Assert.That(Run(MeshOrgWrites.AgentSet, $"{{\"id\":\"{agent}\",\"state\":\"paused\"}}").Row!["state"]!.GetValue<string>(), Is.EqualTo("paused"));

        Assert.That(Run(MeshOrgWrites.MemberRemove, "{\"email\":\"hubbed@example.com\"}"), Is.EqualTo(new MeshOrgWrites.Written(true, null)));
        Assert.That(Run(MeshOrgWrites.MemberRemove, "{\"email\":\"hubbed@example.com\"}").Changed, Is.False);
    }

    /// <summary>M.ORCH-T2586: in a mesh the dump holds the shared tables only, and a write to the machine's own tables leaves it.</summary>
    [Test]
    public void InAMeshTheDumpHoldsOnlyTheSharedTables()
    {
        var db = Joined("dumper");
        MemberRoster.Add(db, "dumped@example.com", "Dumped", MemberRoster.Roles[^1], MemberRoster.Tiers[^1], null, DateTime.UtcNow);
        var dump = File.ReadAllText(db.DumpPath);
        Assert.That(dump, Does.Contain("dumped@example.com"));
        Assert.That(dump, Does.Contain("\n-- members\n").And.Contain("\n-- organizations\n").And.Contain("\n-- org_members\n").And.Contain("\n-- mesh_members\n"));
        Assert.That(dump, Does.Not.Contain("\n-- accounts\n").And.Not.Contain("\n-- state\n").And.Not.Contain("\n-- settings\n"));

        db.SaveState("mesh-dump-test", "{}");
        Assert.That(File.ReadAllText(db.DumpPath), Is.EqualTo(dump), "the machine's own writes don't rewrite the dump in a mesh");
    }
}
