using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5183: with no rendezvous a joiner finds its code's issuer by an announcement only the code's holders can make,
/// and enrols at a join listener that is there only while a code is live, where wrong codes burn it as at the gateway.</summary>
public sealed class LanJoinTests
{
    private static readonly IPAddress Issuer = IPAddress.Parse("192.168.1.20");
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    private readonly List<byte[]> sent = [];
    private string dir = "", codesFile = "";
    private JoinCodes codes = null!;
    private Enrolment enrolment = null!;
    private X509Certificate2 root = null!, issuer = null!, node = null!;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-lan-join-" + Guid.NewGuid().ToString("N")));
        codes = new JoinCodes(codesFile = Path.Combine(dir, "join-codes.json"));
        enrolment = new Enrolment(Path.Combine(dir, "join-requests.json"));
        root = MeshCa.CreateRoot(NodeKeys.Create(), now);
        issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "ISSUER", now);
        var key = NodeKeys.Create();
        node = NodeCertificate.ForTls(NodeCertificate.Issue(issuer, new PublicKey(key), "ISSUER", MeshCa.MeshId(root), now), key);
        sent.Clear();
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private LanJoinIssuer Listening(Func<IPAddress, bool>? onLink = null, Func<IPAddress, Action?>? begin = null) => new(
        SslStreamCertificateContext.Create(node, null, offline: true),
        new LanJoinOptions(0, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)), codesFile,
        (step, from, chain, body, _) => Task.FromResult(step == "submit"
            ? EnrolWire.Submit(body, Convert.FromHexString(chain), from, codes, enrolment, DateTimeOffset.UtcNow)
            : EnrolWire.Collect(body, enrolment, DateTimeOffset.UtcNow)),
        begin ?? (_ => () => { }), _ => { })
    {
        OnLink = onLink ?? (_ => true),
        Addresses = () => [IPAddress.Loopback],
        Send = (packet, _) => { sent.Add(packet); return Task.CompletedTask; },
    };

    private static void NeedsQuic()
    {
        if (!QuicPlatform.Available || !QuicPeerLink.IsSupported) Assert.Ignore("QUIC (MsQuic) isn't available on this machine");
    }

    private LanJoinOffer Offer(string code) => LanJoinWire.Read(sent[^1], IPAddress.Loopback, JoinCodes.MailboxSecret(code), _ => true)!;

    [Test]
    public void Announcement_IsReadOnlyWithItsCode_AndOffersOnlyListedAddressesOnThisNetwork()
    {
        var mailbox = JoinCodes.MailboxSecret(JoinCodes.Generate());
        var fingerprint = LanDiscovery.Fingerprint(node);
        IPAddress other = IPAddress.Parse("192.168.1.21"), far = IPAddress.Parse("10.9.0.1");
        var packet = LanJoinWire.Announce(mailbox, 7445, fingerprint, [far, other, Issuer]);
        bool OnLink(IPAddress a) => !a.Equals(far);

        var offer = LanJoinWire.Read(packet, Issuer, mailbox, OnLink)!;
        Assert.That(offer.EndPoints, Is.EqualTo(new[] { new IPEndPoint(Issuer, 7445), new IPEndPoint(other, 7445) }), "the source first, nothing off the network");
        Assert.That(offer.CertFingerprint, Is.EqualTo(fingerprint));
        var replayed = LanJoinWire.Read(packet, IPAddress.Parse("192.168.1.66"), mailbox, OnLink)!;
        Assert.That(replayed.EndPoints.Select(e => e.Address), Is.EqualTo(new[] { other, Issuer }), "a replayer's own address isn't dialled");

        Assert.That(LanJoinWire.Read(packet, Issuer, JoinCodes.MailboxSecret(JoinCodes.Generate()), OnLink), Is.Null, "another code's");
        Assert.That(LanJoinWire.Read(packet, Issuer, mailbox, _ => false), Is.Null, "no address on this network");
        for (var i = 0; i < packet.Length; i++)
        {
            var changed = packet.ToArray();
            changed[i] ^= 1;
            Assert.That(LanJoinWire.Read(changed, Issuer, mailbox, OnLink), Is.Null, $"byte {i} changed");
        }
        Assert.That(LanDiscovery.Parse(packet), Is.Null, "a node's LAN discovery drops it");
    }

    [Test]
    public void SameSubnet_ComparesThePrefix()
    {
        var own = IPAddress.Parse("100.72.13.174");
        Assert.That(LanJoinWire.SameSubnet(own, 22, IPAddress.Parse("100.72.15.1")), Is.True);
        Assert.That(LanJoinWire.SameSubnet(own, 22, IPAddress.Parse("100.72.16.1")), Is.False);
        Assert.That(LanJoinWire.SameSubnet(own, 32, IPAddress.Parse("100.72.13.175")), Is.False);
        Assert.That(LanJoinWire.SameSubnet(own, 22, IPAddress.Parse("fe80::1")), Is.False);
        Assert.That(LanJoinWire.SameSubnet(own, 0, own), Is.False);
    }

    [Test]
    public async Task Listener_IsThereOnlyWhileACodeIsLive()
    {
        NeedsQuic();
        var side = Listening();
        await side.RoundAsync(now, CancellationToken.None);
        Assert.That(side.ListeningAt, Is.Null, "no code was ever made");
        Assert.That(File.Exists(codesFile), Is.False);
        Assert.That(sent, Is.Empty);

        codes.Issue(now, TimeSpan.FromMinutes(15), 5);
        await side.RoundAsync(now, CancellationToken.None);
        Assert.That(side.ListeningAt, Is.Not.Null);
        Assert.That(sent, Has.Count.EqualTo(1));
        await side.RoundAsync(now.AddSeconds(1), CancellationToken.None);
        Assert.That(sent, Has.Count.EqualTo(1), "the next announcement isn't due");
        await side.RoundAsync(now.AddSeconds(6), CancellationToken.None);
        Assert.That(sent, Has.Count.EqualTo(2));

        await side.RoundAsync(now.AddMinutes(16), CancellationToken.None);
        Assert.That(side.ListeningAt, Is.Null, "the code lapsed");
        Assert.That(sent, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task Join_OverAnAnnouncement_WaitsForApproval_AndTheGrantValidates()
    {
        NeedsQuic();
        var side = Listening();
        var code = codes.Issue(now, TimeSpan.FromMinutes(15), 5).Text;
        await side.RoundAsync(now, CancellationToken.None);
        var key = NodeKeys.Create();
        using var client = new LanEnrolClient(Offer(code), Wait);

        var (answer, problem) = await client.SubmitAsync(code, key, "NEW-PC", "ryan", "Windows 11", CancellationToken.None);
        Assert.That(answer, Is.Not.Null, problem);
        Assert.That(enrolment.Find(answer!.Id)!.Source, Is.EqualTo("127.0.0.1"));
        await side.RoundAsync(now.AddMinutes(1), CancellationToken.None);
        Assert.That(side.ListeningAt, Is.Not.Null, "a used code's join is still to be collected");
        Assert.That((await client.CollectAsync(answer.Id, key, CancellationToken.None)).State, Is.EqualTo(PendingJoin.Pending));

        Assert.That(enrolment.Approve(answer.Id, issuer, [issuer], root, ["ISSUER"], TimeSpan.FromDays(90), "ryan", now).Problem, Is.Null);
        var (state, grant, trouble) = await client.CollectAsync(answer.Id, key, CancellationToken.None);
        Assert.That(state, Is.EqualTo(PendingJoin.Approved), trouble);
        Assert.That(EnrolWire.Check(grant!, key, now), Is.Null);
        await side.RoundAsync(now.AddMinutes(30), CancellationToken.None);
    }

    [Test]
    public async Task WrongCodes_BurnTheLiveOne_AndTheListenerCloses()
    {
        NeedsQuic();
        var side = Listening();
        var code = codes.Issue(now, TimeSpan.FromMinutes(15), 2).Text;
        await side.RoundAsync(now, CancellationToken.None);
        var offer = Offer(code);
        for (var i = 0; i < 2; i++)
        {
            Assert.That(codes.Live(now), Is.EqualTo(1));
            using var client = new LanEnrolClient(offer, Wait);
            var (answer, problem) = await client.SubmitAsync(JoinCodes.Generate(), NodeKeys.Create(), "NEW-PC", "ryan", "Windows 11", CancellationToken.None);
            Assert.That(answer, Is.Null);
            Assert.That(problem, Does.StartWith("403"));
        }
        Assert.That(codes.Live(now), Is.Zero);
        await side.RoundAsync(now.AddSeconds(1), CancellationToken.None);
        Assert.That(side.ListeningAt, Is.Null);
    }

    [Test]
    public async Task Refuses_AnotherCertificate_AnAddressOffThisNetwork_AndTooManyTries()
    {
        NeedsQuic();
        var code = codes.Issue(now, TimeSpan.FromMinutes(15), 5).Text;
        async Task<string?> Submit(LanJoinOffer offer)
        {
            using var client = new LanEnrolClient(offer, Wait);
            return (await client.SubmitAsync(code, NodeKeys.Create(), "NEW-PC", "ryan", "Windows 11", CancellationToken.None)).Problem;
        }

        var throttled = Listening(begin: _ => null);
        await throttled.RoundAsync(now, CancellationToken.None);
        Assert.That(await Submit(Offer(code)), Does.StartWith("429"));
        var impostor = Offer(code) with { CertFingerprint = RandomNumberGenerator.GetBytes(32) };
        Assert.CatchAsync<IOException>(async () => await Submit(impostor), "the code isn't sent to a certificate that wasn't announced");
        await throttled.RoundAsync(now.AddMinutes(16), CancellationToken.None);

        var elsewhere = Listening(onLink: _ => false);
        await elsewhere.RoundAsync(now, CancellationToken.None);
        Assert.CatchAsync<IOException>(async () => await Submit(Offer(code)));
        await elsewhere.RoundAsync(now.AddMinutes(16), CancellationToken.None);
        Assert.That(codes.Live(now), Is.EqualTo(1), "none of these reached the code");
    }
}
