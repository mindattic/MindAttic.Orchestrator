using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Mesh;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T2719: after the shared databases move, a node's two connections change only their address and pin.</summary>
public sealed class MeshRepointTests
{
    private const string Pinned =
        "Data Source=tcp:100.64.0.9,1433;Initial Catalog=MindAttic.Mesh;User ID=mesh_test;Connect Timeout=30;Encrypt=True;Trust Server Certificate=False;Server Certificate=C:\\old\\server-cert.pem;Application Name=MindAttic.SideBar.Mesh";

    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-repoint-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    [Test]
    public void Retarget_SpellsTheHostAsTheTailnetAddress_AndKeepsTheRest()
    {
        var b = new SqlConnectionStringBuilder(MeshRepoint.Retarget(Pinned, "100.64.0.20", null));
        Assert.That(b.DataSource, Is.EqualTo("tcp:100.64.0.20,1433"));
        Assert.That((b.InitialCatalog, b.UserID, b.Password, b.ConnectTimeout, b.ApplicationName),
            Is.EqualTo(("MindAttic.Mesh", "mesh_test", "", 30, "MindAttic.SideBar.Mesh")));
    }

    [Test]
    public void Retarget_WithoutACertificate_ClearsTheOldPin_StaysEncrypted()
    {
        var b = new SqlConnectionStringBuilder(MeshRepoint.Retarget(Pinned, "100.64.0.20", null));
        Assert.That((b.TrustServerCertificate, b.ServerCertificate, b.Encrypt), Is.EqualTo((true, "", SqlConnectionEncryptOption.Mandatory)));
    }

    [Test]
    public void Retarget_WithACertificate_PinsIt()
    {
        var b = new SqlConnectionStringBuilder(MeshRepoint.Retarget(Pinned, "100.64.0.20", @"C:\new\server-cert.pem"));
        Assert.That((b.TrustServerCertificate, b.ServerCertificate), Is.EqualTo((false, @"C:\new\server-cert.pem")));
    }

    [Test]
    public void Retarget_KeepsAPortOtherThanTheDefault()
    {
        var b = new SqlConnectionStringBuilder(MeshRepoint.Retarget("Data Source=tcp:100.64.0.9,14330;Initial Catalog=x", "100.64.0.20", null));
        Assert.That(b.DataSource, Is.EqualTo("tcp:100.64.0.20,14330"));
        Assert.That(MeshRepoint.PortOf("host"), Is.EqualTo(1433));
    }

    [Test]
    public void RewriteFile_RewritesBothFiles_ServerKeysOnlyInTheMeshOne()
    {
        var mesh = Path.Combine(dir, "mesh.json");
        var tickets = Path.Combine(dir, "tickets.json");
        File.WriteAllText(mesh, JsonSerializer.Serialize(new { SqlServer = Pinned, Machine = "node_a", Server = "old-box", ServerAddress = "100.64.0.9" }));
        File.WriteAllText(tickets, JsonSerializer.Serialize(new { SqlServer = Pinned.Replace("MindAttic.Mesh", "MindAttic.Tickets"), Provider = "SqlServer" }));

        Assert.That(MeshRepoint.RewriteFile(mesh, "100.64.0.20", null, "new-box"), Is.True);
        Assert.That(MeshRepoint.RewriteFile(tickets, "100.64.0.20", null), Is.True);

        using var m = JsonDocument.Parse(File.ReadAllText(mesh));
        Assert.That(m.RootElement.GetProperty("Server").GetString(), Is.EqualTo("new-box"));
        Assert.That(m.RootElement.GetProperty("ServerAddress").GetString(), Is.EqualTo("100.64.0.20"));
        Assert.That(m.RootElement.GetProperty("Machine").GetString(), Is.EqualTo("node_a"));
        Assert.That(new SqlConnectionStringBuilder(m.RootElement.GetProperty("SqlServer").GetString()).DataSource, Is.EqualTo("tcp:100.64.0.20,1433"));

        using var t = JsonDocument.Parse(File.ReadAllText(tickets));
        Assert.That(t.RootElement.TryGetProperty("Server", out _), Is.False);
        Assert.That(t.RootElement.GetProperty("Provider").GetString(), Is.EqualTo("SqlServer"));
        var tb = new SqlConnectionStringBuilder(t.RootElement.GetProperty("SqlServer").GetString());
        Assert.That((tb.DataSource, tb.InitialCatalog), Is.EqualTo(("tcp:100.64.0.20,1433", "MindAttic.Tickets")));
    }

    [TestCase("tcp:100.64.0.9,1433", "MindAttic.Orchestrator.node_a", true)]
    [TestCase("tcp:127.0.0.1,14330", "MindAttic.Orchestrator.node_a", true)]
    [TestCase("localhost", "MindAttic.Orchestrator.node_a", false)]
    [TestCase("tcp:100.64.0.9,1433", "MindAttic.Orchestrator", false)]
    [TestCase("tcp:100.64.0.9,1433", "MindAttic.Orchestrator.node_b", false)]
    public void IsNodeStore_OnlyThisMachinesOwnDatabaseOnAnotherServer(string server, string database, bool expected) =>
        Assert.That(MeshRepoint.IsNodeStore($"Data Source={server};Initial Catalog={database};User ID=mesh_test", "node_a"), Is.EqualTo(expected));

    [Test]
    public void RewriteFile_SecondRun_ChangesNothing_MissingFileIgnored()
    {
        var mesh = Path.Combine(dir, "mesh.json");
        File.WriteAllText(mesh, JsonSerializer.Serialize(new { SqlServer = Pinned, Machine = "node_a" }));
        Assert.That(MeshRepoint.RewriteFile(mesh, "100.64.0.20", null, "new-box"), Is.True);
        Assert.That(MeshRepoint.RewriteFile(mesh, "100.64.0.20", null, "new-box"), Is.False);
        Assert.That(MeshRepoint.RewriteFile(Path.Combine(dir, "none.json"), "100.64.0.20", null), Is.False);
        Assert.That(File.Exists(mesh + ".tmp"), Is.False);
    }
}
