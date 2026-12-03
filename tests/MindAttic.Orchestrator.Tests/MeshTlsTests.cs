using System.Security.Authentication;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2635: a node verifies the shared server against the certificate it pinned instead of trusting any.</summary>
public sealed class MeshTlsTests
{
    private const string Unpinned =
        "Data Source=tcp:100.64.0.9,1433;Initial Catalog=MindAttic.Mesh;User ID=mesh_test;Password=pw;Connect Timeout=30;Encrypt=True;Trust Server Certificate=True;Application Name=MindAttic.Orchestrator.Mesh";

    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-tls-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    [Test]
    public void Pinned_RequiresTheCertificate_KeepsEverythingElse()
    {
        var b = new SqlConnectionStringBuilder(MeshTls.Pinned(Unpinned, @"C:\x\server-cert.pem"));
        Assert.That(b.TrustServerCertificate, Is.False);
        Assert.That(b.ServerCertificate, Is.EqualTo(@"C:\x\server-cert.pem"));
        Assert.That(b.Encrypt, Is.EqualTo(SqlConnectionEncryptOption.Mandatory));
        Assert.That((b.DataSource, b.InitialCatalog, b.UserID, b.Password, b.ConnectTimeout), Is.EqualTo(("tcp:100.64.0.9,1433", "MindAttic.Mesh", "mesh_test", "pw", 30)));
    }

    [Test]
    public void IsPinned_OnlyWithACertificateAndNoBlindTrust()
    {
        Assert.That(MeshTls.IsPinned(Unpinned), Is.False);
        Assert.That(MeshTls.IsPinned(MeshTls.Pinned(Unpinned, "c.pem")), Is.True);
        Assert.That(MeshTls.IsPinned(MeshTls.Pinned(Unpinned, "c.pem") + ";Trust Server Certificate=True"), Is.False);
        Assert.That(MeshTls.IsPinned("not a connection string"), Is.False);
    }

    [Test]
    public void PinFile_RewritesTheConnection_KeepsTheOtherProperties_OnceOnly()
    {
        var file = Path.Combine(dir, "database.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new { SqlServer = Unpinned, Machine = "laptop", Server = "box", ServerAddress = "100.64.0.9" }));

        Assert.That(MeshTls.PinFile(file, "c.pem"), Is.True);
        using (var doc = JsonDocument.Parse(File.ReadAllText(file)))
        {
            Assert.That(MeshTls.IsPinned(doc.RootElement.GetProperty("SqlServer").GetString()!), Is.True);
            Assert.That(doc.RootElement.GetProperty("Machine").GetString(), Is.EqualTo("laptop"));
            Assert.That(doc.RootElement.GetProperty("ServerAddress").GetString(), Is.EqualTo("100.64.0.9"));
        }
        Assert.That(MeshTls.PinFile(file, "c.pem"), Is.False);
        Assert.That(MeshTls.PinFile(Path.Combine(dir, "missing.json"), "c.pem"), Is.False);
    }

    [Test]
    public void SameServer_ComparesDataSources()
    {
        Assert.That(MeshTls.SameServer(Unpinned, MeshTls.Pinned(Unpinned, "c.pem")), Is.True);
        Assert.That(MeshTls.SameServer(Unpinned, "Data Source=localhost;Initial Catalog=MindAttic.Tickets"), Is.False);
    }

    [Test]
    public void IsCertificateFailure_LooksThroughInnerExceptions()
    {
        Assert.That(MeshTls.IsCertificateFailure(new InvalidOperationException("outer", new AuthenticationException("remote"))), Is.True);
        Assert.That(MeshTls.IsCertificateFailure(new InvalidOperationException("The remote certificate was rejected")), Is.True);
        Assert.That(MeshTls.IsCertificateFailure(new TimeoutException("A network-related error occurred")), Is.False);
    }
}
