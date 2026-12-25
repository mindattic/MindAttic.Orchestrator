using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>A member's own machine joining as a kept node (M.ORCH-T5002): the keeper comes from the code and is signed, never the joiner's to say.</summary>
[TestFixture]
public class MeshKeptNodeTests
{
    private const string Keeper = "erin@example.com";
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(15), CertLife = TimeSpan.FromDays(90);

    private string dir = null!;
    private JoinCodes codes = null!;
    private Enrolment enrolment = null!;
    private X509Certificate2 root = null!, issuer = null!;

    private string CodesFile => Path.Combine(dir, "join-codes.json");
    private string JoinsFile => Path.Combine(dir, "join-requests.json");

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-kept-" + Guid.NewGuid().ToString("N")));
        codes = new JoinCodes(CodesFile);
        enrolment = new Enrolment(JoinsFile);
        root = MeshCa.CreateRoot(NodeKeys.Create(), Now);
        issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "ISSUER", Now);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private (PendingJoin? Join, string? Problem) Submit(string code, ECDsa key, string machine = "ERIN-PC")
    {
        byte[] chain = Enrolment.ChainHash([issuer]), csr = Enrolment.CreateRequest(key, machine);
        var (join, _, problem) = enrolment.Submit(codes, code, new JoinRequest(machine, "erin", "Windows 11", "10.0.0.9", csr, Enrolment.JoinerMac(code, csr, chain)), chain, Now);
        return (join, problem);
    }

    private (JoinGrant? Grant, string? Problem) Approve(string id, RosterBody? known = null) =>
        enrolment.Approve(id, issuer, [issuer], root, [], CertLife, "owner", Now, known is null ? null : j => known.KeeperConflict(j.NodeId, j.Machine, j.Keeper, Now));

    private X509Certificate2 Node(ECDsa key, string machine, string? keeper = null) =>
        NodeCertificate.Issue(issuer, new PublicKey(key), machine, MeshCa.MeshId(root), Now, CertLife, keeper);

    private static RosterMember Member(X509Certificate2 cert, params string[] roles) => RosterMember.For(cert, roles, "owner", Now);

    private RosterBody Roster(params RosterMember[] members) => RosterBody.First(MeshCa.MeshId(root), [Member(issuer, RosterMember.Issuer), .. members]);

    private string? Check(RosterBody body) => RevocationList.Sign(body, issuer).Check(root, null, Now);

    [Test]
    public void AMembersCode_PutsTheKeeper_InThePromptTheCertificateAndTheRoster()
    {
        var (join, problem) = Submit(codes.Issue(Now, Life, 5, Keeper).Text, NodeKeys.Create());
        Assert.That(problem, Is.Null);
        Assert.That(join!.Describe(), Does.StartWith($"Member {Keeper}'s machine"));

        var grant = Approve(join.Id).Grant!;
        Assert.That(NodeCertificate.ReadKeeper(grant.Certificate), Is.EqualTo((true, Keeper)));
        Assert.That(NodeCertificate.ReadSan(grant.Certificate)!.Value.NodeId, Is.EqualTo(join.NodeId));
        Assert.That(new PeerValidator(root).Validate(grant.Certificate, [issuer], now: Now).Ok, Is.True);
        var member = Member(grant.Certificate, RosterMember.Node);
        Assert.That(member.Keeper, Is.EqualTo(Keeper));
        Assert.That(Check(Roster(member)), Is.Null);
    }

    [Test]
    public void AnOwnersCode_AndACertificateWithNoKeeper_AreTheOwnersOwn()
    {
        var (join, _) = Submit(codes.Issue(Now, Life, 5).Text, NodeKeys.Create(), "RIG");
        Assert.That(join!.Describe(), Does.StartWith("Your own machine"));
        var member = Member(Approve(join.Id).Grant!.Certificate, RosterMember.Node);
        Assert.That(member.Keeper, Is.Null);
        Assert.That(Check(Roster(member)), Is.Null);
    }

    [Test]
    public void ACodeOrJoinThatDoesntSayWhose_IsRefused()
    {
        var code = codes.Issue(Now, Life, 5, Keeper).Text;
        File.WriteAllText(CodesFile, File.ReadAllText(CodesFile).Replace("\"keeper\"", "\"lost\""));
        Assert.That(Submit(code, NodeKeys.Create()).Problem, Does.Contain("doesn't say whose"));

        var (join, _) = Submit(codes.Issue(Now, Life, 5, Keeper).Text, NodeKeys.Create());
        File.WriteAllText(JoinsFile, File.ReadAllText(JoinsFile).Replace("\"keeper\"", "\"lost\""));
        Assert.That(Approve(join!.Id).Problem, Does.Contain("doesn't say whose"));
    }

    [Test]
    public void AWaitingJoin_CantBecomeAnotherPersons_UnderTheSameKey()
    {
        var key = NodeKeys.Create();
        Submit(codes.Issue(Now, Life, 5, Keeper).Text, key);
        Assert.That(Submit(codes.Issue(Now, Life, 5).Text, key).Problem, Does.Contain("already waiting"));
        Assert.That(enrolment.Waiting(Now).Single().Keeper, Is.EqualTo(Keeper));
    }

    [Test]
    public void AKeptJoin_CantTakeAnOwnersMachineName_NorAnOwnersJoinAKeptKey()
    {
        var key = NodeKeys.Create();
        var known = Roster(Member(Node(NodeKeys.Create(), "RIG"), RosterMember.Node), Member(Node(key, "ERIN-PC", Keeper), RosterMember.Node));
        var (named, _) = Submit(codes.Issue(Now, Life, 5, Keeper).Text, NodeKeys.Create(), "rig");
        Assert.That(Approve(named!.Id, known).Problem, Does.Contain("already in the mesh"));
        var (keyed, _) = Submit(codes.Issue(Now, Life, 5).Text, key, "OTHER");
        Assert.That(Approve(keyed!.Id, known).Problem, Does.Contain("already in the mesh"));
    }

    [Test]
    public void ARoster_IsRefused_WhenItDropsAKeeperOrGivesAKeptNodeARole()
    {
        var kept = Member(Node(NodeKeys.Create(), "ERIN-PC", Keeper), RosterMember.Node);
        Assert.That(Check(Roster(kept with { Keeper = null })), Does.Contain("isn't the one its certificate names"));
        Assert.That(Check(Roster(kept with { Keeper = "someone@example.com" })), Does.Contain("isn't the one its certificate names"));
        Assert.That(Check(Roster(kept with { Keeper = "" })), Does.Contain("isn't readable"));
        foreach (var role in new[] { RosterMember.Issuer, RosterMember.Rendezvous })
        {
            var raised = kept with { Roles = [RosterMember.Node, role] };
            Assert.That(raised.Has(role), Is.False);
            Assert.That(raised.Has(RosterMember.Node), Is.True);
            Assert.That(Check(Roster(raised)), Does.Contain("kept node"));
        }
    }

    [Test]
    public void ANewKey_KeepsTheKeeper()
    {
        var oldKey = NodeKeys.Create();
        var oldCert = Node(oldKey, "ERIN-PC", Keeper);
        var (grant, problem) = KeyRotation.Approve(KeyRotation.Create(oldKey, oldCert, NodeKeys.Create()), issuer, [issuer], root,
            Roster(Member(oldCert, RosterMember.Node)), CertLife, TimeSpan.FromHours(1), "owner", Now);
        Assert.That(problem, Is.Null);
        Assert.That(NodeCertificate.ReadKeeper(grant!.Certificate), Is.EqualTo((true, Keeper)));
        Assert.That(Check(grant.Roster), Is.Null);
    }

    [Test]
    public void AKeptNode_CantIssue()
    {
        var file = Path.Combine(dir, "node.cer");
        Assert.That(EnrolIssuer.KeptHere(file), Is.Null, "no node yet");
        File.WriteAllBytes(file, Node(NodeKeys.Create(), "RIG").RawData);
        Assert.That(EnrolIssuer.KeptHere(file), Is.Null, "the owner's own");
        File.WriteAllBytes(file, Node(NodeKeys.Create(), "ERIN-PC", Keeper).RawData);
        Assert.That(EnrolIssuer.KeptHere(file), Does.Contain(Keeper));
        File.WriteAllText(file, "not a certificate");
        Assert.That(EnrolIssuer.KeptHere(file), Does.Contain("can't be read"));
    }

    [Test]
    public void ANodesOwnCertificate_SaysWhoseMachineItIs()
    {
        string file = Path.Combine(dir, "node.cer"), rosterFile = Path.Combine(dir, "roster.json");
        NodeOwnership Read(string machine = "ERIN-PC") => NodeOwnership.Read(file, rosterFile, machine);

        Assert.That(Read().OwnersOwn, Is.True, "not in a mesh by join code: the owner's, as before keepers");
        File.WriteAllBytes(file, Node(NodeKeys.Create(), "ERIN-PC").RawData);
        Assert.That(Read().OwnersOwn, Is.True, "a certificate naming no keeper is the owner's");
        Assert.That(Read().Refusal("deploys"), Is.Null);

        var kept = Node(NodeKeys.Create(), "ERIN-PC", Keeper);
        File.WriteAllBytes(file, kept.RawData);
        Assert.That(Read(), Is.EqualTo(new NodeOwnership(true, Keeper)));
        Assert.That(Read().Refusal("deploys"), Does.Contain(Keeper));

        File.WriteAllText(file, "not a certificate");
        Assert.That(Read(), Is.EqualTo(new NodeOwnership(false, null)));
        Assert.That(Read().OwnersOwn, Is.False, "one that can't say is never taken for the owner's");
        Assert.That(Read().Refusal("deploys"), Is.Not.Null);

        File.Delete(file);
        Assert.That(new RosterStore(rosterFile).Offer(RevocationList.Sign(Roster(Member(kept, RosterMember.Node)), issuer), root, Now), Is.Null);
        Assert.That(Read().Keeper, Is.EqualTo(Keeper), "its certificate gone, the signed roster still says");
        Assert.That(Read("OMNI").OwnersOwn, Is.True);
        File.WriteAllText(rosterFile, "not a roster");
        Assert.That(Read().OwnersOwn, Is.False);
    }

    [Test]
    public void ARotation_ThatNamesAnotherKeeper_IsRefusedByTheNode()
    {
        var newKey = NodeKeys.Create();
        X509Certificate2 kept = Node(NodeKeys.Create(), "ERIN-PC", Keeper), dropped = Node(newKey, "ERIN-PC"), same = Node(newKey, "ERIN-PC", Keeper);
        (X509Certificate2? Certificate, IReadOnlyList<X509Certificate2> Chain, string? Problem) Rotate(X509Certificate2 cert) => EnrolWire.CheckRotation(
            new EnrolRotateAnswer(Convert.ToBase64String(cert.RawData), [Convert.ToBase64String(issuer.RawData)], RevocationList.Sign(Roster(), issuer)), newKey, root, Now, kept);

        Assert.That(Rotate(same).Problem, Is.Null);
        Assert.That(Rotate(dropped).Certificate, Is.Null);
        Assert.That(Rotate(dropped).Problem, Does.Contain("keeper"));
    }
}
