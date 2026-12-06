using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2711: the mesh SQL password lives only in the sealed sql-login.json, and database.json files keep working
/// with or without it.</summary>
public sealed class MeshSqlLoginTests
{
    private const string Bare = "Data Source=tcp:db-host,1433;Initial Catalog=MindAttic.Mesh;User ID=mesh_test;Encrypt=True;Application Name=Test";

    /// <summary>A reversible stand-in for DPAPI: XOR, refusing anything not sealed by it.</summary>
    private static readonly MeshSqlLogin.Protector Fake = new(
        d => [0x5A, .. d.Select(x => (byte)(x ^ 0x33))],
        d => d.Length > 0 && d[0] == 0x5A ? d.Skip(1).Select(x => (byte)(x ^ 0x33)).ToArray() : null);

    private string dir = "";
    private string LoginFile => Path.Combine(dir, "sql-login.json");

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-sql-login-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private string WriteDb(string name, string connection, string? extra = null)
    {
        var file = Path.Combine(dir, name);
        File.WriteAllText(file, extra is null
            ? JsonSerializer.Serialize(new Dictionary<string, string> { ["SqlServer"] = connection })
            : JsonSerializer.Serialize(new Dictionary<string, string> { ["SqlServer"] = connection, ["Machine"] = extra }));
        return file;
    }

    private static string ConnectionIn(string file) => JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("SqlServer").GetString()!;

    [Test]
    public void Fill_AddsTheSealedPassword_OnlyForTheSameLogin()
    {
        MeshSqlLogin.Write("MESH_TEST", "s3cret", LoginFile, Fake);
        Assert.That(new SqlConnectionStringBuilder(MeshSqlLogin.Fill(Bare, LoginFile, Fake)).Password, Is.EqualTo("s3cret"));
        var other = Bare.Replace("mesh_test", "mesh_other");
        Assert.That(MeshSqlLogin.Fill(other, LoginFile, Fake), Is.EqualTo(other));
        var withPassword = Bare + ";Password=inline";
        Assert.That(MeshSqlLogin.Fill(withPassword, LoginFile, Fake), Is.EqualTo(withPassword));
        var integrated = "Data Source=localhost;Integrated Security=True";
        Assert.That(MeshSqlLogin.Fill(integrated, LoginFile, Fake), Is.EqualTo(integrated));
    }

    [Test]
    public void Fill_LeavesTheConnection_WhenNothingUnseals()
    {
        Assert.That(MeshSqlLogin.Fill(Bare, LoginFile, Fake), Is.EqualTo(Bare));
        File.WriteAllText(LoginFile, """{"Login":"mesh_test","Protected":"00ff"}""");
        Assert.That(MeshSqlLogin.Fill(Bare, LoginFile, Fake), Is.EqualTo(Bare));
        File.WriteAllText(LoginFile, "not json");
        Assert.That(MeshSqlLogin.Fill(Bare, LoginFile, Fake), Is.EqualTo(Bare));
    }

    [Test]
    public void Seal_WritesTheSealedFile_StripsBoth_KeepsOtherProperties_AndIsIdempotent()
    {
        var mesh = WriteDb("mesh.json", Bare + ";Password=s3cret", "box1");
        var tickets = WriteDb("tickets.json", Bare.Replace("MindAttic.Mesh", "MindAttic.Tickets") + ";Password=s3cret");

        var (ok, _) = MeshSqlLogin.Seal([mesh, tickets], LoginFile, Fake);
        Assert.That(ok, Is.True);
        Assert.That(MeshSqlLogin.Read(LoginFile, Fake), Is.EqualTo(("mesh_test", "s3cret")));
        foreach (var file in new[] { mesh, tickets })
        {
            Assert.That(File.ReadAllText(file), Does.Not.Contain("s3cret"));
            Assert.That(new SqlConnectionStringBuilder(MeshSqlLogin.Fill(ConnectionIn(file), LoginFile, Fake)).Password, Is.EqualTo("s3cret"));
        }
        Assert.That(JsonDocument.Parse(File.ReadAllText(mesh)).RootElement.GetProperty("Machine").GetString(), Is.EqualTo("box1"));

        var before = (File.ReadAllText(mesh), File.ReadAllText(tickets), File.ReadAllText(LoginFile));
        var (again, lines) = MeshSqlLogin.Seal([mesh, tickets], LoginFile, Fake);
        Assert.That(again, Is.True, string.Join("\n", lines));
        Assert.That((File.ReadAllText(mesh), File.ReadAllText(tickets), File.ReadAllText(LoginFile)), Is.EqualTo(before));
    }

    [Test]
    public void Seal_RefusesAndChangesNothing_WhenTheSealedFileDisagrees()
    {
        var mesh = WriteDb("mesh.json", Bare + ";Password=s3cret");
        MeshSqlLogin.Write("mesh_test", "different", LoginFile, Fake);
        var before = File.ReadAllText(mesh);
        Assert.That(MeshSqlLogin.Seal([mesh], LoginFile, Fake).Ok, Is.False);
        Assert.That(File.ReadAllText(mesh), Is.EqualTo(before));
    }

    [Test]
    public void Seal_RefusesAndChangesNothing_WhenTheFilesDisagree()
    {
        var mesh = WriteDb("mesh.json", Bare + ";Password=one");
        var tickets = WriteDb("tickets.json", Bare + ";Password=two");
        Assert.That(MeshSqlLogin.Seal([mesh, tickets], LoginFile, Fake).Ok, Is.False);
        Assert.That(File.Exists(LoginFile), Is.False);
        Assert.That(File.ReadAllText(mesh), Does.Contain("one"));
    }

    [Test]
    public void Seal_StripsNothing_WhenTheWrittenCopyDoesNotUnseal()
    {
        var mesh = WriteDb("mesh.json", Bare + ";Password=s3cret");
        var broken = new MeshSqlLogin.Protector(Fake.Protect, _ => null);
        Assert.That(MeshSqlLogin.Seal([mesh], LoginFile, broken).Ok, Is.False);
        Assert.That(File.ReadAllText(mesh), Does.Contain("s3cret"));
    }

    [Test]
    public void MeshConfig_Load_FillsFromTheSealedFileBesideIt()
    {
        var mesh = WriteDb("database.json", Bare, "box1");
        MeshSqlLogin.Write("mesh_test", "s3cret", LoginFile);
        var config = MeshConfig.Load(mesh);
        Assert.That(new SqlConnectionStringBuilder(config!.ConnectionString).Password, Is.EqualTo("s3cret"));
    }

    [Test]
    public void Dpapi_RoundTrips()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("DPAPI is Windows only.");
        MeshSqlLogin.Write("mesh_test", "s3cret", LoginFile);
        Assert.That(File.ReadAllText(LoginFile), Does.Contain("01000000d08c9ddf"));
        Assert.That(MeshSqlLogin.Read(LoginFile), Is.EqualTo(("mesh_test", "s3cret")));
    }

    [Test]
    public void MigrateMesh_SavesNoPassword_AndConfiguredReadsItBackFilled()
    {
        MeshSqlLogin.Write("mesh_test", "s3cret", LoginFile, Fake);
        var mesh = new MeshConfig(MeshSqlLogin.Fill(Bare, LoginFile, Fake)!, "box1");

        var target = OrchestratorServer.ForMesh(mesh, LoginFile, Fake);
        Assert.That(target, Is.Not.Null);
        var (connection, saved) = target!.Value;
        Assert.That(new SqlConnectionStringBuilder(connection).InitialCatalog, Is.EqualTo("MindAttic.Orchestrator.box1"));
        Assert.That(new SqlConnectionStringBuilder(connection).Password, Is.EqualTo("s3cret"));

        var file = Path.Combine(dir, "orchestrator-database.json");
        OrchestratorServer.Configure(saved, file);
        Assert.That(File.ReadAllText(file), Does.Not.Contain("s3cret").And.Not.Contain("Password"));
        var read = new SqlConnectionStringBuilder(OrchestratorServer.ReadConfig(file, LoginFile, Fake));
        Assert.That(read.Password, Is.EqualTo("s3cret"));
        Assert.That(read.InitialCatalog, Is.EqualTo("MindAttic.Orchestrator.box1"));
        Assert.That(read.UserID, Is.EqualTo("mesh_test"));
    }

    [Test]
    public void MigrateMesh_RefusesWhenTheSealedLoginWouldntFillItBack()
    {
        MeshSqlLogin.Write("mesh_other", "s3cret", LoginFile, Fake);
        var mesh = new MeshConfig(new SqlConnectionStringBuilder(Bare) { Password = "s3cret" }.ConnectionString, "box1");
        Assert.That(OrchestratorServer.ForMesh(mesh, LoginFile, Fake), Is.Null);
    }
}
