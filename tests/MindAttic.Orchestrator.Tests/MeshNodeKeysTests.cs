using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3694: each node has a DPAPI-sealed P-256 key, a NodeId that is its key's hash, and a certificate an issuer
/// under the mesh root signs; peers accept only certificates that chain to their own mesh root.</summary>
public sealed class MeshNodeKeysTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-keys-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private sealed record Mesh(X509Certificate2 Root, X509Certificate2 Issuer, string MeshId);

    private static Mesh NewMesh()
    {
        using var rootKey = NodeKeys.Create();
        using var issuerKey = NodeKeys.Create();
        var root = MeshCa.CreateRoot(rootKey, Now);
        return new Mesh(root, MeshCa.CreateIssuer(root, issuerKey, "ISSUER", Now), MeshCa.MeshId(root));
    }

    private static X509Certificate2 NodeCert(Mesh mesh, ECDsa key, string machine = "NODE-1", TimeSpan? lifetime = null) =>
        NodeCertificate.Issue(mesh.Issuer, new PublicKey(key), machine, mesh.MeshId, Now, lifetime);

    [Test]
    public void LoadOrCreate_MakesTheKeyOnce_AndLoadsTheSameKeyBack()
    {
        var file = Path.Combine(dir, "node.key.dpapi");
        Assert.That(NodeKeys.Load(file), Is.Null);
        using var made = NodeKeys.LoadOrCreate(file);
        using var loaded = NodeKeys.LoadOrCreate(file);
        Assert.That(loaded.ExportSubjectPublicKeyInfo(), Is.EqualTo(made.ExportSubjectPublicKeyInfo()));
        Assert.That(made.KeySize, Is.EqualTo(256));
    }

    [Test]
    public void TheKeyFile_IsSealed_NotThePlainKey()
    {
        var file = Path.Combine(dir, "node.key.dpapi");
        using var key = NodeKeys.LoadOrCreate(file);
        var onDisk = File.ReadAllBytes(file);
        var pkcs8 = key.ExportPkcs8PrivateKey();
        Assert.That(onDisk.AsSpan().IndexOf(pkcs8.AsSpan(pkcs8.Length - 32)), Is.EqualTo(-1));
        Assert.Throws<CryptographicException>(() => ECDsa.Create().ImportPkcs8PrivateKey(onDisk, out _));
    }

    [Test]
    public void NodeId_IsStable_32LowercaseBase32_AndDiffersPerKey()
    {
        var file = Path.Combine(dir, "node.key.dpapi");
        string first;
        using (var key = NodeKeys.LoadOrCreate(file)) first = NodeKeys.NodeId(key);
        using (var again = NodeKeys.Load(file)!) Assert.That(NodeKeys.NodeId(again), Is.EqualTo(first));
        Assert.That(first, Does.Match("^[a-z2-7]{32}$"));
        using var other = NodeKeys.Create();
        Assert.That(NodeKeys.NodeId(other), Is.Not.EqualTo(first));
    }

    [Test]
    public void NodeId_IsTheHashOfTheSubjectPublicKeyInfo()
    {
        // Known vector: 20 bytes of SHA-256("") base32-encoded.
        Assert.That(NodeKeys.NodeId(ReadOnlySpan<byte>.Empty), Is.EqualTo("4oymiquy7qobjgx36tejs35zeqt24qpe"));
    }

    [Test]
    public void NodeCertificate_CarriesTheNodeIdAndMesh_AndChainsToTheRoot()
    {
        var mesh = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCert(mesh, key);
        Assert.That(NodeCertificate.ReadSan(cert), Is.EqualTo((mesh.MeshId, NodeKeys.NodeId(key))));
        Assert.That(NodeKeys.NodeId(cert), Is.EqualTo(NodeKeys.NodeId(key)));
        Assert.That(cert.Subject, Is.EqualTo("CN=NODE-1"));
        Assert.That(cert.SerialNumberBytes.Length, Is.EqualTo(16));

        var check = new PeerValidator(mesh.Root).Validate(cert, [mesh.Issuer], NodeKeys.NodeId(key), Now.AddDays(1));
        Assert.That(check, Is.EqualTo(new PeerCheck(true, NodeKeys.NodeId(key), "")));
        using var withKey = NodeCertificate.WithKey(cert, key);
        Assert.That(withKey.HasPrivateKey, Is.True);
    }

    [Test]
    public void AnotherMeshsRoot_IsRefused()
    {
        var mine = NewMesh();
        var theirs = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCert(theirs, key);
        var check = new PeerValidator(mine.Root).Validate(cert, [theirs.Issuer], now: Now.AddDays(1));
        Assert.That(check.Ok, Is.False);
    }

    [Test]
    public void ACertificateSignedByAnUntrustedIssuer_ForThisMeshId_IsRefused()
    {
        var mine = NewMesh();
        var rogue = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCertificate.Issue(rogue.Issuer, new PublicKey(key), "NODE-1", mine.MeshId, Now);
        var check = new PeerValidator(mine.Root).Validate(cert, [rogue.Issuer], now: Now.AddDays(1));
        Assert.That(check.Ok, Is.False);
        Assert.That(check.Reason, Does.StartWith("the certificate doesn't chain to the mesh root"));
    }

    [Test]
    public void TheWrongExpectedPeer_ARevokedNode_AndARevokedIssuer_AreRefused()
    {
        var mesh = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCert(mesh, key);
        var nodeId = NodeKeys.NodeId(key);

        using var someoneElse = NodeKeys.Create();
        Assert.That(new PeerValidator(mesh.Root).Validate(cert, [mesh.Issuer], NodeKeys.NodeId(someoneElse), Now.AddDays(1)).Ok, Is.False);
        Assert.That(new PeerValidator(mesh.Root, id => id == nodeId).Validate(cert, [mesh.Issuer], now: Now.AddDays(1)).Reason, Is.EqualTo("the node is revoked"));
        var issuerId = NodeKeys.NodeId(mesh.Issuer);
        Assert.That(new PeerValidator(mesh.Root, id => id == issuerId).Validate(cert, [mesh.Issuer], now: Now.AddDays(1)).Reason, Is.EqualTo("the node's issuer is revoked"));
    }

    [Test]
    public void AnExpiredCertificate_IsRefused()
    {
        var mesh = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCert(mesh, key, lifetime: TimeSpan.FromDays(30));
        Assert.That(new PeerValidator(mesh.Root).Validate(cert, [mesh.Issuer], now: Now.AddDays(31)).Ok, Is.False);
    }

    [Test]
    public void NeedsRenewal_AtTwoThirdsOfItsLife()
    {
        var mesh = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCert(mesh, key, lifetime: TimeSpan.FromDays(90));
        Assert.That(NodeCertificate.NeedsRenewal(cert, Now.AddDays(59)), Is.False);
        Assert.That(NodeCertificate.NeedsRenewal(cert, Now.AddDays(61)), Is.True);
    }

    [Test]
    public void ANodeCertificate_NeverOutlivesItsIssuer()
    {
        var mesh = NewMesh();
        using var key = NodeKeys.Create();
        using var cert = NodeCert(mesh, key, lifetime: TimeSpan.FromDays(5000));
        Assert.That(cert.NotAfter, Is.LessThanOrEqualTo(mesh.Issuer.NotAfter));
    }

    [Test]
    public void RootExport_RoundTripsWithThePassphrase_AndRefusesAnyOther()
    {
        using var root = NodeKeys.Create();
        var export = MeshCa.ExportRoot(root, "correct horse battery staple");
        using var back = MeshCa.ImportRoot(export, "correct horse battery staple");
        Assert.That(back.ExportSubjectPublicKeyInfo(), Is.EqualTo(root.ExportSubjectPublicKeyInfo()));
        Assert.Throws<CryptographicException>(() => MeshCa.ImportRoot(export, "wrong"));
    }
}
