using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A throwaway MindAttic.Mesh.Test.&lt;guid&gt; database on the SQL Server this machine's mesh config names, made for one
/// fixture and dropped after it; never the live MindAttic.Mesh. Ignores the fixture when there is no mesh config or no server.</summary>
internal static class MeshTestDb
{
    public static MeshConfig Create(string machine, out string name)
    {
        var c = MeshConfig.Load();
        if (c is null) Assert.Ignore("No mesh config on this machine (" + MeshConfig.FilePath + ").");
        name = "MindAttic.Mesh.Test." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using var master = new SqlConnection(new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            master.Open();
            using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}];";
            command.ExecuteNonQuery();
        }
        catch (SqlException ex) { Assert.Ignore("Can't create a throwaway mesh test database: " + ex.Message); }
        return new MeshConfig(new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = name }.ConnectionString, machine);
    }

    public static void Drop(MeshConfig? config, string? name)
    {
        if (config is null || name is null) return;
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection(new SqlConnectionStringBuilder(config.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        master.Open();
        using var command = master.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];";
        command.ExecuteNonQuery();
    }

    public static void Exec(MeshConfig config, string sql)
    {
        using var connection = new SqlConnection(config.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>M.ORCH-T2588: each machine's gateway URL, pin and join nonce on its own <c>mesh_members</c> row.</summary>
[Category("Mesh")]
public sealed class MeshMembersTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => config = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    [SetUp]
    public void SetUp()
    {
        new MeshMembers(config!).List();
        MeshTestDb.Exec(config!, "DELETE dbo.mesh_members;");
    }

    [Test]
    public void Serve_writes_url_and_pin_on_its_own_row()
    {
        var members = new MeshMembers(config!);
        members.Serve("https://100.64.0.1:7443", new string('A', 64));
        members.Serve("https://100.64.0.2:7443", new string('B', 64));
        var row = members.Find("alpha");
        Assert.That(row, Is.Not.Null);
        Assert.That(row!.GatewayUrl, Is.EqualTo("https://100.64.0.2:7443"));
        Assert.That(row.GatewayPin, Is.EqualTo(new string('B', 64)));
        Assert.That(row.Protocol, Is.EqualTo(MeshClaims.Protocol));
        Assert.That(members.List(), Has.Count.EqualTo(1));
    }

    [Test]
    public void Heartbeat_keeps_the_gateway_columns()
    {
        var members = new MeshMembers(config!);
        members.Serve("https://100.64.0.1:7443", null);
        new MeshClaims(config!, 10, 30).Heartbeat("1.2.3");
        var row = members.Find("alpha")!;
        Assert.That(row.GatewayUrl, Is.EqualTo("https://100.64.0.1:7443"));
        Assert.That(row.Version, Is.EqualTo("1.2.3"));
    }

    [Test]
    public void A_fresh_nonce_matches_and_an_old_or_wrong_one_does_not()
    {
        var members = new MeshMembers(config!);
        var nonce = members.NewJoinNonce();
        Assert.That(members.NonceMatches("alpha", nonce, 10), Is.True);
        Assert.That(members.NonceMatches("alpha", nonce[..^1] + (nonce[^1] == '0' ? '1' : '0'), 10), Is.False);
        Assert.That(members.NonceMatches("beta", nonce, 10), Is.False);
        Assert.That(members.NonceMatches("alpha", null, 10), Is.False);
        var newer = members.NewJoinNonce();
        Assert.That(members.NonceMatches("alpha", nonce, 10), Is.False, "a new nonce replaces the old");
        MeshTestDb.Exec(config!, "UPDATE dbo.mesh_members SET join_nonce_at = DATEADD(MINUTE, -11, SYSUTCDATETIME());");
        Assert.That(members.NonceMatches("alpha", newer, 10), Is.False, "older than the window");
    }

    [Test]
    public void A_nonce_is_spent_once()
    {
        var members = new MeshMembers(config!);
        var nonce = members.NewJoinNonce();
        Assert.That(members.SpendNonce("alpha", nonce[..^1] + (nonce[^1] == '0' ? '1' : '0'), 10), Is.False);
        Assert.That(members.SpendNonce("alpha", nonce, 10), Is.True);
        Assert.That(members.SpendNonce("alpha", nonce, 10), Is.False, "M.ORCH-T2600: a replayed nonce fails");
        Assert.That(members.NonceMatches("alpha", nonce, 10), Is.False);
    }

    [Test]
    public void Remove_deletes_the_row()
    {
        var members = new MeshMembers(config!);
        members.Serve("https://100.64.0.1:7443", null);
        Assert.That(members.Remove("alpha"), Is.True);
        Assert.That(members.Find("alpha"), Is.Null);
        Assert.That(members.Remove("alpha"), Is.False);
    }
}
