using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3782: the joiner keeps the roster its grant carries, a link's hello hands the newer roster to the side holding
/// the older one, and the rendezvous refuses a node its roster copy revokes.</summary>
public sealed class MeshRosterGossipTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly TimeSpan Life = TimeSpan.FromDays(90);
    private string dir = "";
    private X509Certificate2 root = null!, issuer = null!;

    [SetUp]
    public void SetUp()
    {
        Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-gossip-" + Guid.NewGuid().ToString("N")));
        root = MeshCa.CreateRoot(NodeKeys.Create(), Now);
        issuer = MeshCa.CreateIssuer(root, NodeKeys.Create(), "ISSUER", Now);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(dir, recursive: true);

    private X509Certificate2 Node(string machine)
    {
        using var key = NodeKeys.Create();
        return NodeCertificate.Issue(issuer, new PublicKey(key), machine, MeshCa.MeshId(root), Now, Life);
    }

    private RosterBody First(params X509Certificate2[] nodes) => RosterBody.First(MeshCa.MeshId(root),
        [RosterMember.For(issuer, [RosterMember.Issuer], "owner", Now), .. nodes.Select(n => RosterMember.For(n, [RosterMember.Node], "owner", Now))]);

    private RosterStore Store(string name) => new(Path.Combine(dir, name + ".json"));

    [Test]
    public void Joiner_HoldsTheRoster_ItsGrantCarries()
    {
        var joiner = Node("LAPTOP");
        var roster = RevocationList.Sign(First(joiner), issuer);
        var wire = JsonSerializer.Serialize(new EnrolCollectAnswer(PendingJoin.Approved, Convert.ToBase64String(joiner.RawData),
            [Convert.ToBase64String(issuer.RawData)], Convert.ToBase64String(root.RawData), ["ISSUER"], roster), EnrolWire.Json);

        var grant = EnrolWire.Grant(JsonSerializer.Deserialize<EnrolCollectAnswer>(wire, EnrolWire.Json)!);
        Assert.That(grant?.Roster, Is.Not.Null);
        var store = Store("joiner");
        var problem = EnrolWire.Keep(grant!, Path.Combine(dir, "node.cer"), Path.Combine(dir, "chain.pem"), Path.Combine(dir, "root.cer"),
            Path.Combine(dir, "peers.json"), store, Now);

        Assert.That(problem, Is.Null);
        Assert.That(store.Roster!.Version, Is.EqualTo(1));
        Assert.That(store.Roster.Member(NodeKeys.NodeId(joiner)), Is.Not.Null);
    }

    [Test]
    public async Task Hello_HandsTheNewerRoster_ToTheOlderSide_WhicheverOpens()
    {
        var laptop = Node("LAPTOP");
        var v1 = First(laptop);
        var v2 = v1.Revoke(NodeKeys.NodeId(laptop), "lost", "owner", NodeKeys.NodeId(issuer), Now).Roster!;

        foreach (var olderOpens in new[] { true, false })
        {
            var older = Store($"older-{olderOpens}");
            var newer = Store($"newer-{olderOpens}");
            Assert.That(older.Offer(RevocationList.Sign(v1, issuer), root, Now), Is.Null);
            Assert.That(newer.Offer(RevocationList.Sign(v2, issuer), root, Now), Is.Null);
            var olderGossip = new RosterGossip(older, root);
            var newerGossip = new RosterGossip(newer, root);
            RosterBody? applied = null;
            olderGossip.Applied += body => applied = body;
            newerGossip.Applied += _ => Assert.Fail("the newer side took a roster");

            var (a, b) = await PairAsync();
            await using (a)
            await using (b)
            {
                var (opener, answerer) = olderOpens ? (olderGossip, newerGossip) : (newerGossip, olderGossip);
                var opened = opener.ExchangeAsync(a);
                var hello = await RosterGossip.ReadAsync(b);
                Assert.That(RosterGossip.IsHello(hello), Is.True);
                var answered = await answerer.AnswerAsync(b, hello!);
                Assert.That(await opened || answered, Is.True);
            }

            Assert.That(older.Roster!.Version, Is.EqualTo(2));
            Assert.That(older.Refuses(NodeKeys.NodeId(laptop)), Is.True);
            Assert.That(applied?.Version, Is.EqualTo(2));
            Assert.That(newer.Roster!.Version, Is.EqualTo(2));
        }
    }

    [Test]
    public void Rendezvous_RefusesANode_ItsRosterRevokes()
    {
        var laptop = Node("LAPTOP");
        var rosters = new RendezvousRosters(Path.Combine(dir, "rosters"), [root]);
        var gate = new RendezvousGate([root], rosters.Refuses);
        var meshId = MeshCa.MeshId(root);
        var v1 = First(laptop);
        Assert.That(rosters.Offer(meshId, RevocationList.Sign(v1, issuer), Now).Problem, Is.Null);
        Assert.That(gate.Check(laptop, [issuer], out _, Now).Ok, Is.True);

        var v2 = v1.Revoke(NodeKeys.NodeId(laptop), "lost", "owner", NodeKeys.NodeId(issuer), Now).Roster!;
        var (problem, refused) = rosters.Offer(meshId, RevocationList.Sign(v2, issuer), Now);
        Assert.That(problem, Is.Null);
        Assert.That(refused, Is.EqualTo(new[] { NodeKeys.NodeId(laptop) }));
        Assert.That(rosters.Signed(meshId)!.Read()!.Version, Is.EqualTo(2));

        var check = gate.Check(laptop, [issuer], out var mesh, Now);
        Assert.That(check.Ok, Is.False);
        Assert.That(mesh, Is.Null);

        var registry = new RendezvousRegistry(TimeSpan.FromMinutes(1));
        registry.Register(meshId, NodeKeys.NodeId(laptop), [new RendezvousCandidate("lan", "10.0.0.2:7447")], null);
        foreach (var nodeId in refused) registry.Drop(meshId, nodeId);
        Assert.That(registry.Find(meshId, NodeKeys.NodeId(laptop)), Is.Null);
        Assert.That(rosters.Offer(meshId, RevocationList.Sign(v1, issuer), Now).Problem, Does.Contain("isn't newer"));
    }

    private static async Task<(Stream, Stream)> PairAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var client = new TcpClient();
            var accepted = listener.AcceptTcpClientAsync();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            return (client.GetStream(), (await accepted).GetStream());
        }
        finally { listener.Stop(); }
    }
}
