using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Ui.Dashboard.Notices;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3780: join-code enrolment over the gateway. A submit body is answered with the pending join and the issuer's
/// MAC; collecting it needs a proof from the joiner's key, waits while no person has answered, and once approved hands back a
/// certificate that validates against the mesh root; an issuer kept on a node loads back with its key; pending joins raise a notice.</summary>
public sealed class MeshEnrolWireTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private string dir = "";
    private JoinCodes codes = null!;
    private Enrolment enrolment = null!;
    private X509Certificate2 root = null!, issuer = null!;
    private byte[] chainHash = [];

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-enrol-" + Guid.NewGuid().ToString("N")));
        codes = new JoinCodes(Path.Combine(dir, "join-codes.json"));
        enrolment = new Enrolment(Path.Combine(dir, "join-requests.json"));
        root = MeshCa.CreateRoot(NodeKeys.Create(), Now);
        issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "ISSUER", Now);
        chainHash = SHA256.HashData(issuer.RawData);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private string SubmitBody(string code, ECDsa key, byte[]? seen = null)
    {
        var csr = Enrolment.CreateRequest(key, "NEW-PC");
        return JsonSerializer.Serialize(new EnrolSubmitBody(code, "NEW-PC", "ryan", "Windows 11", Convert.ToBase64String(csr),
            Convert.ToBase64String(Enrolment.JoinerMac(code, csr, seen ?? chainHash))), EnrolWire.Json);
    }

    private static string CollectBody(string id, ECDsa key) =>
        JsonSerializer.Serialize(new EnrolCollectBody(id, Convert.ToBase64String(Enrolment.CollectProof(key, id))), EnrolWire.Json);

    [Test]
    public void Submit_ThenCollect_WaitsForApproval_AndTheGrantValidates()
    {
        var key = NodeKeys.Create();
        var code = codes.Issue(Now, TimeSpan.FromMinutes(15), 5).Text;
        var (exit, json) = EnrolWire.Submit(SubmitBody(code, key), chainHash, "192.168.1.20", codes, enrolment, Now.AddMinutes(1));
        Assert.That(exit, Is.EqualTo(EnrolWire.Ok), json);
        Assert.That(json, Does.Not.Contain(code.Split('-')[0] + "-"), "the answer never carries the code");
        var answer = JsonSerializer.Deserialize<EnrolSubmitAnswer>(json, EnrolWire.Json)!;
        Assert.That(answer.Id, Is.EqualTo(NodeKeys.NodeId(key)[..8]));
        Assert.That(enrolment.Find(answer.Id)!.Source, Is.EqualTo("192.168.1.20"));
        Assert.That(Convert.FromBase64String(answer.IssuerMac), Has.Length.EqualTo(32));

        var (waitExit, waiting) = EnrolWire.Collect(CollectBody(answer.Id, key), enrolment, Now.AddMinutes(2));
        Assert.That(waitExit, Is.EqualTo(EnrolWire.Waiting));
        Assert.That(JsonSerializer.Deserialize<EnrolCollectAnswer>(waiting, EnrolWire.Json)!.Certificate, Is.Null, "nothing before approval");

        Assert.That(enrolment.Approve(answer.Id, issuer, [issuer], root, ["ISSUER"], TimeSpan.FromDays(90), "ryan", Now.AddMinutes(3)).Problem, Is.Null);
        var (okExit, granted) = EnrolWire.Collect(CollectBody(answer.Id, key), enrolment, Now.AddMinutes(4));
        Assert.That(okExit, Is.EqualTo(EnrolWire.Ok), granted);
        var grant = EnrolWire.Grant(JsonSerializer.Deserialize<EnrolCollectAnswer>(granted, EnrolWire.Json)!)!;
        Assert.That(grant.Peers, Is.EqualTo(new[] { "ISSUER" }));
        Assert.That(EnrolWire.Check(grant, key, Now.AddMinutes(5)), Is.Null);
        Assert.That(EnrolWire.Check(grant, NodeKeys.Create(), Now.AddMinutes(5)), Is.Not.Null, "the certificate is for the joiner's key only");
    }

    [Test]
    public void Collect_WithAnotherKeysProof_IsRefused()
    {
        var key = NodeKeys.Create();
        var code = codes.Issue(Now, TimeSpan.FromMinutes(15), 5).Text;
        var (_, json) = EnrolWire.Submit(SubmitBody(code, key), chainHash, "10.0.0.2", codes, enrolment, Now);
        var id = JsonSerializer.Deserialize<EnrolSubmitAnswer>(json, EnrolWire.Json)!.Id;
        Assert.That(EnrolWire.Collect(CollectBody(id, NodeKeys.Create()), enrolment, Now).Exit, Is.EqualTo(EnrolWire.Refused));
        Assert.That(EnrolWire.Collect(CollectBody("zzzzzzzz", key), enrolment, Now).Exit, Is.EqualTo(EnrolWire.Refused));
    }

    [Test]
    public void Collect_PastTheCodesLifetime_ReadsRefused()
    {
        var key = NodeKeys.Create();
        var code = codes.Issue(Now, TimeSpan.FromMinutes(15), 5).Text;
        var (_, json) = EnrolWire.Submit(SubmitBody(code, key), chainHash, "10.0.0.2", codes, enrolment, Now);
        var id = JsonSerializer.Deserialize<EnrolSubmitAnswer>(json, EnrolWire.Json)!.Id;
        var (exit, answer) = EnrolWire.Collect(CollectBody(id, key), enrolment, Now.AddMinutes(16));
        Assert.That(exit, Is.EqualTo(EnrolWire.Refused));
        Assert.That(answer, Does.Contain(PendingJoin.Refused));
    }

    [Test]
    public void Submit_RefusesMalformedBodies_AndAChainTheJoinerDidntSee()
    {
        var key = NodeKeys.Create();
        var code = codes.Issue(Now, TimeSpan.FromMinutes(15), 5).Text;
        Assert.That(EnrolWire.Submit("not json", chainHash, "10.0.0.2", codes, enrolment, Now).Exit, Is.EqualTo(EnrolWire.Refused));
        Assert.That(EnrolWire.Submit("""{"code":"a","machine":"x"}""", chainHash, "10.0.0.2", codes, enrolment, Now).Exit, Is.EqualTo(EnrolWire.Refused));
        var (exit, json) = EnrolWire.Submit(SubmitBody(code, key, seen: new byte[32]), chainHash, "10.0.0.2", codes, enrolment, Now);
        Assert.That(exit, Is.EqualTo(EnrolWire.Refused));
        Assert.That(json, Does.Contain("doesn't match"));
        Assert.That(enrolment.Waiting(Now), Is.Empty);
    }

    [Test]
    public void Issuer_KeptOnANode_LoadsBackWithItsKey()
    {
        var key = NodeKeys.Create();
        var made = MeshCa.CreateIssuer(root, key, "ISSUER", Now);
        string keyFile = Path.Combine(dir, "issuer.key.dpapi"), certFile = Path.Combine(dir, "issuer.cer");
        Assert.That(MeshCa.LoadIssuer(keyFile, certFile), Is.Null);
        MeshCa.SaveIssuer(made, key, keyFile, certFile);
        Assert.That(File.ReadAllBytes(keyFile), Is.Not.EqualTo(key.ExportPkcs8PrivateKey()), "the key is sealed, not stored plain");
        using var loaded = MeshCa.LoadIssuer(keyFile, certFile)!;
        Assert.That(loaded.HasPrivateKey, Is.True);
        Assert.That(loaded.Thumbprint, Is.EqualTo(made.Thumbprint));
        var node = NodeCertificate.Issue(loaded, new PublicKey(NodeKeys.Create()), "NEW-PC", MeshCa.MeshId(root), Now);
        Assert.That(new PeerValidator(root).Validate(node, [loaded], null, Now).Ok, Is.True);
    }

    [Test]
    public void PendingJoins_RaiseANotice_NamingEachMachineAndKey()
    {
        Assert.That(StatusNotices.PendingJoins([]), Is.Null);
        var join = new PendingJoin("abcdefgh", "abcdefgh" + new string('a', 24), "NEW-PC", "ryan", "Windows 11", "10.0.0.2", "", Now.AddMinutes(15));
        var notice = StatusNotices.PendingJoins([join])!;
        Assert.That(notice.IsError, Is.False);
        Assert.That(notice.Text, Does.Contain("1 machine"));
        Assert.That(notice.Detail, Does.Contain("NEW-PC").And.Contain("abcdefgh").And.Contain("mesh approve"));
    }
}
