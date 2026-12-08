using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3696: the roster is signed by an issuer (or the root) with a version that only goes up; a node keeps the
/// highest it is offered, so a revoked peer is refused and an older list is ignored; a node rotates its key without joining
/// again, the new key standing for the same machine and the old one accepted only for the grace period.</summary>
public sealed class MeshRevocationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Life = TimeSpan.FromDays(90), Grace = TimeSpan.FromHours(24);
    private string dir = "";
    private X509Certificate2 root = null!, issuer = null!;
    private RosterStore store = null!;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-roster-" + Guid.NewGuid().ToString("N")));
        root = MeshCa.CreateRoot(NodeKeys.Create(), Now);
        issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "ISSUER", Now);
        store = new RosterStore(Path.Combine(dir, "roster.json"));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private (ECDsa Key, X509Certificate2 Cert) Node(string machine)
    {
        var key = NodeKeys.Create();
        return (key, NodeCertificate.WithKey(NodeCertificate.Issue(issuer, new PublicKey(key), machine, MeshCa.MeshId(root), Now, Life), key));
    }

    private RosterBody First(params X509Certificate2[] nodes) => RosterBody.First(MeshCa.MeshId(root),
        [RosterMember.For(issuer, [RosterMember.Issuer], "owner", Now), .. nodes.Select(n => RosterMember.For(n, [RosterMember.Node], "owner", Now))]);

    [Test]
    public void RevokedPeer_IsRefused_ByTheValidatorOnTheStoresHook()
    {
        var (_, laptop) = Node("LAPTOP");
        var roster = First(laptop);
        Assert.That(store.Offer(RevocationList.Sign(roster, issuer), root, Now), Is.Null);
        var validator = new PeerValidator(root, store.Refuses);
        Assert.That(validator.Validate(laptop, [issuer], now: Now).Ok, Is.True);

        var (revoked, problem) = roster.Revoke(NodeKeys.NodeId(laptop), "lost", "owner", NodeKeys.NodeId(issuer), Now);
        Assert.That(problem, Is.Null);
        Assert.That(store.Offer(RevocationList.Sign(revoked!, issuer), root, Now), Is.Null);

        var check = validator.Validate(laptop, [issuer], now: Now);
        Assert.That(check.Ok, Is.False);
        Assert.That(check.Reason, Is.EqualTo("the node is revoked"));
        Assert.That(store.Certificate(NodeKeys.NodeId(laptop)), Is.Null);
    }

    [Test]
    public void OlderOrSameVersion_IsIgnored_AndTheHigherKept()
    {
        var (_, laptop) = Node("LAPTOP");
        var v1 = First(laptop);
        var v2 = v1.Revoke(NodeKeys.NodeId(laptop), "lost", "owner", NodeKeys.NodeId(issuer), Now).Roster!;
        Assert.That(store.Offer(RevocationList.Sign(v2, issuer), root, Now), Is.Null);

        Assert.That(store.Offer(RevocationList.Sign(v1, issuer), root, Now), Does.Contain("isn't newer"));
        Assert.That(store.Offer(RevocationList.Sign(v2 with { Revoked = [] }, issuer), root, Now), Does.Contain("isn't newer"));
        Assert.That(store.Roster!.Version, Is.EqualTo(2));
        Assert.That(store.Refuses(NodeKeys.NodeId(laptop)), Is.True);
    }

    [Test]
    public void Roster_FromARevokedIssuer_OrAnotherMesh_OrTampered_IsRefused()
    {
        var other = MeshCa.CreateIssuer(root, NodeKeys.Create(), "OTHER", Now);
        var roster = First().With(RosterMember.For(other, [RosterMember.Issuer], "owner", Now));
        Assert.That(store.Offer(RevocationList.Sign(roster, issuer), root, Now), Is.Null);
        var revoked = roster.Revoke(NodeKeys.NodeId(other), "stolen", "owner", NodeKeys.NodeId(issuer), Now).Roster!;
        Assert.That(store.Offer(RevocationList.Sign(revoked, issuer), root, Now), Is.Null);

        Assert.That(store.Offer(RevocationList.Sign(revoked with { Version = 9 }, other), root, Now), Is.EqualTo("the roster's signer is revoked"));
        var forged = RevocationList.Sign(revoked with { Version = 9 }, issuer);
        Assert.That(store.Offer(forged with { Body = forged.Body.Replace("\"version\":9", "\"version\":10") }, root, Now), Is.EqualTo("the roster's signature isn't valid"));
        var elsewhere = MeshCa.CreateRoot(NodeKeys.Create(), Now);
        Assert.That(RevocationList.Sign(revoked with { Version = 9 }, issuer).Check(elsewhere, store.Roster, Now), Is.EqualTo("the roster is for another mesh"));
    }

    [Test]
    public void Issuer_CantRevokeItself_ButTheRootOverridesIt()
    {
        var roster = First();
        Assert.That(store.Offer(RevocationList.Sign(roster, issuer), root, Now), Is.Null);
        var issuerId = NodeKeys.NodeId(issuer);
        Assert.That(roster.Revoke(issuerId, "oops", "owner", issuerId, Now).Problem, Does.Contain("can't revoke itself"));

        var byRoot = roster.Revoke(issuerId, "stolen", "owner", NodeKeys.NodeId(root), Now).Roster!;
        Assert.That(store.Offer(RevocationList.Sign(byRoot, root), root, Now), Is.Null);
        Assert.That(store.Offer(RevocationList.Sign(byRoot with { Version = 3 }, issuer), root, Now), Is.EqualTo("the roster's signer is revoked"));
    }

    [Test]
    public void Rotation_KeepsTheMachine_AndTheOldKeyDrainsThenIsRefused()
    {
        var (oldKey, oldCert) = Node("LAPTOP");
        var roster = First(oldCert);
        using var newKey = NodeKeys.Create();
        var (grant, problem) = KeyRotation.Approve(KeyRotation.Create(oldKey, oldCert, newKey), issuer, [issuer], root, roster, Life, Grace, "owner", Now);
        Assert.That(problem, Is.Null);
        var next = grant!.Roster;
        string oldId = NodeKeys.NodeId(oldCert), newId = NodeKeys.NodeId(newKey);

        Assert.That(NodeKeys.NodeId(grant.Certificate), Is.EqualTo(newId));
        Assert.That(grant.Certificate.GetNameInfo(X509NameType.SimpleName, false), Is.EqualTo("LAPTOP"));
        Assert.That(next.Version, Is.EqualTo(roster.Version + 1));
        Assert.That(KeyRotation.MachineOf(next, newId), Is.EqualTo("LAPTOP"));
        Assert.That(KeyRotation.MachineOf(next, oldId), Is.EqualTo("LAPTOP"));
        Assert.That(next.Member(newId)!.PreviousNodeId, Is.EqualTo(oldId));
        Assert.That(KeyRotation.Current(next, oldId), Is.EqualTo(newId));
        Assert.That(next.Member(newId)!.Roles, Is.EqualTo(roster.Member(oldId)!.Roles));

        var validator = new PeerValidator(root, id => next.Refuses(id, Now + Grace - TimeSpan.FromMinutes(1)));
        Assert.That(validator.Validate(oldCert, [issuer], now: Now).Ok, Is.True);
        Assert.That(validator.Validate(grant.Certificate, [issuer], now: Now).Ok, Is.True);
        Assert.That(next.Refuses(oldId, Now + Grace), Is.True);
        Assert.That(next.Refuses(newId, Now + Grace), Is.False);
    }

    [Test]
    public void Rotation_NotSignedByTheOldKey_OrFromARevokedNode_IsRefused()
    {
        var (oldKey, oldCert) = Node("LAPTOP");
        var roster = First(oldCert);
        using var newKey = NodeKeys.Create();
        using var stranger = NodeKeys.Create();
        var request = KeyRotation.Create(stranger, oldCert, newKey);
        Assert.That(KeyRotation.Approve(request, issuer, [issuer], root, roster, Life, Grace, "owner", Now).Problem,
            Is.EqualTo("the request isn't signed by the current key"));

        var revoked = roster.Revoke(NodeKeys.NodeId(oldCert), "lost", "owner", NodeKeys.NodeId(issuer), Now).Roster!;
        Assert.That(KeyRotation.Approve(KeyRotation.Create(oldKey, oldCert, newKey), issuer, [issuer], root, revoked, Life, Grace, "owner", Now).Problem,
            Does.Contain("the node is revoked"));
    }

    [Test]
    public void NonIssuer_RotatesThroughAnIssuer_AndKeepsItsIdentity()
    {
        var (oldKey, oldCert) = Node("LAPTOP");
        var signed = RevocationList.Sign(First(oldCert), issuer);
        Assert.That(store.Offer(signed, root, Now), Is.Null);
        var mine = new RosterStore(Path.Combine(dir, "laptop-roster.json"));
        Assert.That(mine.Offer(signed, root, Now), Is.Null);
        using var newKey = NodeKeys.Create();

        var body = JsonSerializer.Serialize(KeyRotation.Create(oldKey, oldCert, newKey), EnrolWire.Json);
        var (exit, json) = EnrolWire.Rotate(body, issuer, root, store, Life, Grace, "owner", Now);
        Assert.That(exit, Is.EqualTo(EnrolWire.Ok), json);
        Assert.That(store.Roster!.Version, Is.EqualTo(2), "the issuer keeps the roster recording the rotation");

        var answer = JsonSerializer.Deserialize<EnrolRotateAnswer>(json, EnrolWire.Json)!;
        var (cert, chain, problem) = EnrolWire.CheckRotation(answer, newKey, root, Now);
        Assert.That(problem, Is.Null);
        string keyFile = Path.Combine(dir, "node.key.dpapi"), certFile = Path.Combine(dir, "node.cer"), chainFile = Path.Combine(dir, "chain.pem");
        EnrolWire.KeepRotated(newKey, cert!, chain, keyFile, certFile, chainFile);
        Assert.That(mine.Offer(answer.Roster, root, Now), Is.Null);

        string oldId = NodeKeys.NodeId(oldCert), newId = NodeKeys.NodeId(newKey);
        using (var kept = NodeKeys.Load(keyFile)) Assert.That(NodeKeys.NodeId(kept!), Is.EqualTo(newId));
        using (var keptCert = X509CertificateLoader.LoadCertificateFromFile(certFile)) Assert.That(NodeKeys.NodeId(keptCert), Is.EqualTo(newId));
        Assert.That(File.Exists(keyFile + ".next") || File.Exists(certFile + ".next"), Is.False);
        Assert.That(KeyRotation.MachineOf(mine.Roster!, newId), Is.EqualTo("LAPTOP"));
        Assert.That(KeyRotation.Current(mine.Roster!, oldId), Is.EqualTo(newId));
        Assert.That(mine.Roster!.Refuses(oldId, Now + Grace - TimeSpan.FromMinutes(1)), Is.False, "the old key drains for the grace period");
        Assert.That(mine.Roster!.Refuses(oldId, Now + Grace), Is.True);
    }

    [Test]
    public void RemoteRotation_NotSignedByTheOldKey_IsRefused_AndTheRosterUnchanged()
    {
        var (_, oldCert) = Node("LAPTOP");
        Assert.That(store.Offer(RevocationList.Sign(First(oldCert), issuer), root, Now), Is.Null);
        using var newKey = NodeKeys.Create();
        using var stranger = NodeKeys.Create();
        var (exit, json) = EnrolWire.Rotate(JsonSerializer.Serialize(KeyRotation.Create(stranger, oldCert, newKey), EnrolWire.Json),
            issuer, root, store, Life, Grace, "owner", Now);
        Assert.That(exit, Is.EqualTo(EnrolWire.Refused));
        Assert.That(json, Does.Contain("isn't signed by the current key"));
        Assert.That(store.Roster!.Version, Is.EqualTo(1));
        Assert.That(EnrolWire.Rotate("not json", issuer, root, store, Life, Grace, "owner", Now).Exit, Is.EqualTo(EnrolWire.Refused));
    }
}
