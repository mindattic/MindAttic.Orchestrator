using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3782: the joiner keeps the roster its grant carries, a link's hello hands the newer roster to the side holding
/// the older one, and the rendezvous refuses a node its roster copy revokes. M.ORCH-T3795: the exchange runs on a roster channel
/// of the links' one ChannelRegistry, which is all that accepts a link's streams.</summary>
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
    public async Task AdoptedLink_IsServedByTheManagersRegistry_WhichAnswersARosterHello_WhicheverOpens()
    {
        var laptop = Node("LAPTOP");
        var v1 = First(laptop);
        var v2 = v1.Revoke(NodeKeys.NodeId(laptop), "lost", "owner", NodeKeys.NodeId(issuer), Now).Roster!;
        var wait = TimeSpan.FromSeconds(20);

        foreach (var olderOpens in new[] { true, false })
        {
            var older = Store($"served-older-{olderOpens}");
            var newer = Store($"served-newer-{olderOpens}");
            Assert.That(older.Offer(RevocationList.Sign(v1, issuer), root, Now), Is.Null);
            Assert.That(newer.Offer(RevocationList.Sign(v2, issuer), root, Now), Is.Null);
            var olderGossip = new RosterGossip(older, root);
            var newerGossip = new RosterGossip(newer, root);
            var applied = new TaskCompletionSource<RosterBody>(TaskCreationOptions.RunContinuationsAsynchronously);
            olderGossip.Applied += body => applied.TrySetResult(body);

            var linkRoot = MeshChannelTests.Root();
            await using var olderManager = new PeerConnectionManager(MeshChannelTests.Node(linkRoot), PeerLinkOptions.Default);
            await using var newerManager = new PeerConnectionManager(MeshChannelTests.Node(linkRoot), PeerLinkOptions.Default);
            olderGossip.Attach(olderManager);
            newerGossip.Attach(newerManager);
            Assert.That(olderManager.Channels.Serves(ChannelKinds.Roster), Is.True);

            var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
            Assert.That(olderManager.Adopt(dialled), Is.SameAs(dialled));
            Assert.That(newerManager.Adopt(accepted), Is.SameAs(accepted));

            var kept = olderOpens
                ? await olderGossip.OpenAsync(olderManager.Channels, dialled).WaitAsync(wait)
                : await newerGossip.OpenAsync(newerManager.Channels, accepted).WaitAsync(wait);

            Assert.That(kept, Is.EqualTo(olderOpens), "only the older side keeps a roster");
            Assert.That((await applied.Task.WaitAsync(wait)).Version, Is.EqualTo(2));
            Assert.That(older.Roster!.Version, Is.EqualTo(2));
            Assert.That(newer.Roster!.Version, Is.EqualTo(2));
        }
    }

    [Test]
    public async Task RosterChannel_IsRefused_OnALinkWhoseRegistryDoesNotServeIt()
    {
        var store = Store("unserved");
        Assert.That(store.Offer(RevocationList.Sign(First(Node("LAPTOP")), issuer), root, Now), Is.Null);
        var gossip = new RosterGossip(store, root);
        await using var manager = new PeerConnectionManager(MeshChannelTests.Node(MeshChannelTests.Root()), PeerLinkOptions.Default);
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var opening = dialled;
        manager.Adopt(accepted);

        var refused = Assert.ThrowsAsync<ChannelRefusedException>(async () =>
            await gossip.OpenAsync(new ChannelRegistry(ChannelOptions.Default), dialled).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.That(refused!.Reason, Does.Contain("doesn't serve roster"));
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
