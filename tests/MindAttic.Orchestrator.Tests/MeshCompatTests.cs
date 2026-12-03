using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2568: the version-skew guard. The mesh's protocol is the newest a live member speaks; a machine behind it is
/// refused claims, and machines on different protocols don't pair or pace together.</summary>
public sealed class MeshCompatTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 14, 0, 0, DateTimeKind.Utc);

    private static MeshMembers.Member Member(string machine, int protocol, DateTime lastSeen) =>
        new(machine, protocol, "1", "https://100.64.0.1:7443", null, lastSeen, null);

    [Test]
    public void Newest_IsTheNewestLiveProtocol_NeverOlderThanThisBuilds()
    {
        Assert.That(MeshCompat.Newest([Member("rig", 1, Now), Member("laptop", 3, Now.AddSeconds(-30))], Now, 600, mine: 1), Is.EqualTo(3));
        Assert.That(MeshCompat.Newest([Member("rig", 1, Now)], Now, 600, mine: 2), Is.EqualTo(2));
        Assert.That(MeshCompat.Newest([], Now, 600, mine: 1), Is.EqualTo(1));
    }

    [Test]
    public void Newest_IgnoresALostMember()
    {
        Assert.That(MeshCompat.Newest([Member("rig", 1, Now), Member("laptop", 3, Now.AddSeconds(-601))], Now, 600, mine: 1), Is.EqualTo(1));
    }

    [Test]
    public void ClaimRefusal_OnlyWhenTheMeshIsAhead()
    {
        Assert.That(MeshCompat.ClaimRefusal("laptop", 1, 1), Is.Null);
        Assert.That(MeshCompat.ClaimRefusal("laptop", 2, 1), Is.Null);
        Assert.That(MeshCompat.ClaimRefusal("laptop", 1, 2), Does.StartWith("LAPTOP needs update"));
    }

    [Test]
    public void Compatible_IsOneProtocol()
    {
        Assert.That(MeshCompat.Compatible(MeshClaims.Protocol), Is.True);
        Assert.That(MeshCompat.Compatible(MeshClaims.Protocol + 1), Is.False);
        Assert.That(MeshCompat.Compatible(MeshClaims.Protocol - 1), Is.False);
    }

    [Test]
    public void IsStale_PastTheWindow()
    {
        Assert.That(MeshCompat.IsStale(Now.AddSeconds(-600), Now, 600), Is.False);
        Assert.That(MeshCompat.IsStale(Now.AddSeconds(-601), Now, 600), Is.True);
    }
}

/// <summary>M.ORCH-T2568 against the real SQL Server this machine's mesh config names (ignored when it has none), in a throwaway
/// database dropped after: a claim is refused while a live member speaks a newer protocol, and granted once that member is lost.</summary>
[Category("Mesh")]
public sealed class MeshCompatDbTests
{
    private MeshConfig config = null!;
    private string? throwaway;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var c = MeshConfig.Load();
        if (c is null) Assert.Ignore("No mesh config on this machine (" + MeshConfig.FilePath + ").");
        var name = "MindAttic.Mesh.Test." + Guid.NewGuid().ToString("N")[..8];
        try { Exec(new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = "master" }.ConnectionString, $"CREATE DATABASE [{name}];"); }
        catch (SqlException ex) { Assert.Ignore("Can't create a throwaway mesh test database: " + ex.Message); }
        throwaway = name;
        config = c! with { ConnectionString = new SqlConnectionStringBuilder(c!.ConnectionString) { InitialCatalog = name }.ConnectionString };
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (throwaway is null) return;
        SqlConnection.ClearAllPools();
        Exec(new SqlConnectionStringBuilder(config.ConnectionString) { InitialCatalog = "master" }.ConnectionString,
            $"ALTER DATABASE [{throwaway}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{throwaway}];");
    }

    private static void Exec(string connectionString, string sql)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Test]
    public void Claim_IsRefusedBehindANewerLiveProtocol_AndGrantedOnceThatMemberIsLost()
    {
        var mesh = new MeshClaims(config with { Machine = "skew-old" }, 10, 30, peerStaleSeconds: 600);
        mesh.Heartbeat("1");
        Exec(config.ConnectionString, $"""
            INSERT dbo.mesh_members (machine, protocol, version, joined, last_seen) VALUES (N'skew-new', {MeshClaims.Protocol + 1}, N'2', SYSUTCDATETIME(), SYSUTCDATETIME());
            """);
        var refused = mesh.Claim("SKEW-T1", "Repo", 1, null, null);
        Assert.That(refused.Granted, Is.False);
        Assert.That(refused.Refused, Does.StartWith("SKEW-OLD needs update"));
        Assert.That(mesh.Holder("SKEW-T1"), Is.Null, "a refused claim leaves no row");

        Exec(config.ConnectionString, "UPDATE dbo.mesh_members SET last_seen = DATEADD(SECOND, -601, SYSUTCDATETIME()) WHERE machine = N'skew-new';");
        Assert.That(mesh.Claim("SKEW-T1", "Repo", 1, null, null).Granted, Is.True);
    }
}
