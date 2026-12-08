using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3695: an issuer hands out one-time 8-word join codes (15 minutes, burned after 5 wrong tries, kept only as
/// hashes); a joiner redeems one with a certificate request bound to the code and the issuer's chain; nothing is issued until a
/// person approves, and the certificate it gets validates as a member of the mesh.</summary>
public sealed class MeshEnrolmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(15);
    private string dir = "";
    private JoinCodes codes = null!;
    private Enrolment enrolment = null!;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-join-" + Guid.NewGuid().ToString("N")));
        codes = new JoinCodes(Path.Combine(dir, "join-codes.json"));
        enrolment = new Enrolment(Path.Combine(dir, "join-requests.json"));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    [Test]
    public void WordList_Has2048UniqueSortedWords()
    {
        Assert.That(JoinWords.All, Has.Length.EqualTo(2048));
        Assert.That(JoinWords.All, Is.Unique);
        Assert.That(JoinWords.All, Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Issue_MakesEightListWords_AndKeepsOnlyTheHash()
    {
        var code = codes.Issue(Now, Life, 5);
        Assert.That(code.Text.Split('-'), Has.Length.EqualTo(8));
        Assert.That(JoinCodes.Normalize(code.Text), Is.EqualTo(code.Text));
        Assert.That(code.Expires, Is.EqualTo(Now + Life));
        var stored = File.ReadAllText(Path.Combine(dir, "join-codes.json"));
        Assert.That(stored, Does.Not.Contain(code.Text.Split('-')[0] + "-"));
        Assert.That(stored, Does.Contain(JoinCodes.Hash(code.Text)));
    }

    [Test]
    public void Redeem_AcceptsTheCodeOnce_ForgivingCaseAndSpaces()
    {
        var code = codes.Issue(Now, Life, 5);
        Assert.That(codes.Redeem(code.Text.ToUpperInvariant().Replace('-', ' '), Now.AddMinutes(1)).Result, Is.EqualTo(JoinRedeem.Ok));
        Assert.That(codes.Redeem(code.Text, Now.AddMinutes(2)).Result, Is.EqualTo(JoinRedeem.Wrong));
    }

    [Test]
    public void Redeem_RefusesAnExpiredCode()
    {
        var code = codes.Issue(Now, Life, 5);
        Assert.That(codes.Redeem(code.Text, Now + Life).Result, Is.EqualTo(JoinRedeem.Expired));
        Assert.That(codes.Live(Now), Is.Zero);
    }

    [Test]
    public void WrongTries_BurnTheCode_AfterTheLimit()
    {
        var code = codes.Issue(Now, Life, 5);
        for (var i = 0; i < 4; i++) Assert.That(codes.Redeem(JoinCodes.Generate(), Now).Result, Is.EqualTo(JoinRedeem.Wrong));
        Assert.That(codes.Live(Now), Is.EqualTo(1));
        Assert.That(codes.Redeem("not a code at all", Now).Result, Is.EqualTo(JoinRedeem.Wrong));
        Assert.That(codes.Live(Now), Is.Zero);
        Assert.That(codes.Redeem(code.Text, Now).Result, Is.EqualTo(JoinRedeem.Wrong));
    }

    private sealed record Issuer(X509Certificate2 Root, X509Certificate2 Cert, X509Certificate2[] Presented);

    private static Issuer NewIssuer()
    {
        var root = MeshCa.CreateRoot(NodeKeys.Create(), Now);
        var issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "ISSUER", Now);
        return new Issuer(root, issuer, [issuer, root]);
    }

    private static JoinRequest Request(string code, byte[] chainHash, out string nodeId)
    {
        var key = NodeKeys.Create();
        nodeId = NodeKeys.NodeId(key);
        var csr = Enrolment.CreateRequest(key, "NEW-PC");
        return new JoinRequest("NEW-PC", "ryan", "Windows 11", "192.168.1.20", csr, Enrolment.JoinerMac(code, csr, chainHash));
    }

    [Test]
    public void Join_WaitsForApproval_ThenItsCertificateValidates()
    {
        var issuer = NewIssuer();
        var chainHash = Enrolment.ChainHash(issuer.Presented);
        var code = codes.Issue(Now, Life, 5).Text;
        var request = Request(code, chainHash, out var nodeId);

        var (join, issuerMac, problem) = enrolment.Submit(codes, code, request, chainHash, Now.AddMinutes(1));
        Assert.That(problem, Is.Null);
        Assert.That(join!.NodeId, Is.EqualTo(nodeId));
        Assert.That(join.Describe(), Does.Contain("NEW-PC").And.Contain(nodeId[..8]));
        Assert.That(Enrolment.IssuerIsGenuine(code, request.Csr, chainHash, issuerMac!), Is.True);
        Assert.That(enrolment.Waiting(Now.AddMinutes(2)).Select(j => j.Id), Is.EqualTo(new[] { join.Id }));
        Assert.That(enrolment.Find(join.Id)!.Certificate, Is.Null, "nothing is issued before a person approves");

        var (grant, refused) = enrolment.Approve(join.Id, issuer.Cert, [issuer.Cert], issuer.Root, ["SNOWCRASH"], TimeSpan.FromDays(90), "ryan", Now.AddMinutes(3));
        Assert.That(refused, Is.Null);
        Assert.That(grant!.Peers, Is.EqualTo(new[] { "SNOWCRASH" }));
        Assert.That(grant.Certificate.NotAfter.ToUniversalTime(), Is.EqualTo(Now.AddMinutes(3).AddDays(90).UtcDateTime).Within(TimeSpan.FromMinutes(10)));
        var check = new PeerValidator(grant.Root).Validate(grant.Certificate, grant.Chain, nodeId, Now.AddMinutes(4));
        Assert.That(check.Ok, Is.True, check.Reason);
        Assert.That(enrolment.Waiting(Now.AddMinutes(4)), Is.Empty);
        Assert.That(enrolment.Approve(join.Id, issuer.Cert, [issuer.Cert], issuer.Root, [], TimeSpan.FromDays(90), "ryan", Now.AddMinutes(4)).Grant, Is.Null);
    }

    [Test]
    public void Approval_NotGivenInTheCodesLifetime_IsRefused()
    {
        var issuer = NewIssuer();
        var chainHash = Enrolment.ChainHash(issuer.Presented);
        var code = codes.Issue(Now, Life, 5).Text;
        var (join, _, _) = enrolment.Submit(codes, code, Request(code, chainHash, out _), chainHash, Now.AddMinutes(1));
        var (grant, problem) = enrolment.Approve(join!.Id, issuer.Cert, [issuer.Cert], issuer.Root, [], TimeSpan.FromDays(90), "ryan", Now + Life);
        Assert.That(grant, Is.Null);
        Assert.That(problem, Does.Contain("in time"));
    }

    [Test]
    public void Refuse_IssuesNothing()
    {
        var issuer = NewIssuer();
        var chainHash = Enrolment.ChainHash(issuer.Presented);
        var code = codes.Issue(Now, Life, 5).Text;
        var (join, _, _) = enrolment.Submit(codes, code, Request(code, chainHash, out _), chainHash, Now);
        Assert.That(enrolment.Refuse(join!.Id, "ryan"), Is.True);
        Assert.That(enrolment.Approve(join.Id, issuer.Cert, [issuer.Cert], issuer.Root, [], TimeSpan.FromDays(90), "ryan", Now).Grant, Is.Null);
    }

    [Test]
    public void Submit_RefusesAChainTheJoinerDidntSee_AndAWrongCode()
    {
        var issuer = NewIssuer();
        var seen = Enrolment.ChainHash(issuer.Presented);
        var code = codes.Issue(Now, Life, 5).Text;
        var request = Request(code, seen, out _);
        var other = Enrolment.ChainHash(NewIssuer().Presented);
        Assert.That(enrolment.Submit(codes, code, request, other, Now).Problem, Does.Contain("doesn't match"));
        Assert.That(enrolment.Submit(codes, code, request, seen, Now).Problem, Does.Contain("isn't valid"), "the code was used up");
        Assert.That(enrolment.Waiting(Now), Is.Empty);
    }

    [Test]
    public void IssuerMac_FromAnotherCode_IsNotGenuine()
    {
        var issuer = NewIssuer();
        var chainHash = Enrolment.ChainHash(issuer.Presented);
        var code = codes.Issue(Now, Life, 5).Text;
        var request = Request(code, chainHash, out _);
        Assert.That(Enrolment.IssuerIsGenuine(code, request.Csr, chainHash, Enrolment.IssuerMac(JoinCodes.Generate(), request.Csr, chainHash)), Is.False);
    }
}
