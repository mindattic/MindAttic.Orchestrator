using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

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
        var c = MeshConfig.Load();
        if (c is null) Assert.Ignore("No mesh config on this machine (" + MeshConfig.FilePath + ").");
        var name = "MindAttic.Mesh.Test." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using var master = new SqlConnection(new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            master.Open();
            using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}];";
            command.ExecuteNonQuery();
        }
        catch (SqlException ex) { Assert.Ignore("Can't create a throwaway mesh test database: " + ex.Message); }
        throwaway = name;
        config = c! with { ConnectionString = new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = name }.ConnectionString };
        dir = Path.Combine(Path.GetTempPath(), "mesh-org-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (throwaway is null) return;
        SqlConnection.ClearAllPools();
        using (var master = new SqlConnection(new SqlConnectionStringBuilder(config.ConnectionString) { InitialCatalog = "master" }.ConnectionString))
        {
            master.Open();
            using var command = master.CreateCommand();
            command.CommandText = $"ALTER DATABASE [{throwaway}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{throwaway}];";
            command.ExecuteNonQuery();
        }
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
