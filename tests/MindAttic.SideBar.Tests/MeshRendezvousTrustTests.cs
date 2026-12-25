using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5182: the rendezvous's name is resolved again on every registration, so a new address is used after a failure,
/// and its certificate is accepted only with the rendezvous role in the roster held here.</summary>
public sealed class MeshRendezvousTrustTests
{
    private string dir = "";

    [SetUp]
    public void MakeDir() => dir = Directory.CreateTempSubdirectory("mesh-rdv-trust").FullName;

    [TearDown]
    public void DropDir() => Directory.Delete(dir, true);

    private static X509Certificate2 Root()
    {
        using var key = NodeKeys.Create();
        return MeshCa.CreateRoot(key, DateTimeOffset.UtcNow);
    }

    private static X509Certificate2 Issue(X509Certificate2 root, string name)
    {
        using var key = NodeKeys.Create();
        var cert = NodeCertificate.Issue(root, new PublicKey(key), name, MeshCa.MeshId(root), DateTimeOffset.UtcNow);
        return NodeCertificate.ForTls(cert, key);
    }

    private PeerLinkSecurity Node(X509Certificate2 root, params RosterMember[] members)
    {
        var store = new RosterStore(Path.Combine(dir, "roster.json"));
        var roster = RevocationList.Sign(RosterBody.First(MeshCa.MeshId(root), members), root);
        Assert.That(store.Offer(roster, root, DateTimeOffset.UtcNow), Is.Null);
        return PeerLinkSecurity.For(root, SslStreamCertificateContext.Create(Issue(root, "NODE"), null, offline: true), store);
    }

    private static RosterMember Member(X509Certificate2 cert, string role) => RosterMember.For(cert, [role], "test", DateTimeOffset.UtcNow);

    [Test]
    public void OnlyTheRendezvousRoleMakesARendezvous()
    {
        var root = Root();
        X509Certificate2 rendezvous = Issue(root, "RDV"), node = Issue(root, "PEER"), unlisted = Issue(root, "NEW"), stranger = Issue(Root(), "RDV");
        var self = Node(root, Member(rendezvous, RosterMember.Rendezvous), Member(node, RosterMember.Node));

        Assert.That(self.CheckRendezvous(rendezvous).Ok, Is.True, self.CheckRendezvous(rendezvous).Reason);
        Assert.That(self.CheckRendezvous(node).Ok, Is.False);
        Assert.That(self.CheckRendezvous(node).Reason, Does.Contain("rendezvous role"));
        Assert.That(self.CheckRendezvous(unlisted).Ok, Is.False);
        Assert.That(self.CheckRendezvous(stranger).Ok, Is.False);
    }

    [Test]
    public async Task TheNameIsResolvedAgainAfterAFailure()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var names = new List<string>();
        // The first answer is an address nothing listens on, the second the host's new one.
        using var client = new RendezvousClient(new Uri($"https://rdv.example.com:{port}/"), Node(Root()), TimeSpan.FromSeconds(10), (name, _) =>
        {
            names.Add(name);
            return Task.FromResult(new[] { names.Count == 1 ? IPAddress.Parse("127.0.0.2") : IPAddress.Loopback });
        });

        Assert.CatchAsync(async () => await client.RegisterAsync([], null));
        Assert.That(listener.Pending(), Is.False);

        var arrived = listener.AcceptSocketAsync();
        var second = client.RegisterAsync([], null);
        (await arrived.WaitAsync(TimeSpan.FromSeconds(10))).Dispose();
        Assert.CatchAsync(async () => await second, "the listener speaks no TLS");
        Assert.That(names, Is.EqualTo(new[] { "rdv.example.com", "rdv.example.com" }));
    }
}
