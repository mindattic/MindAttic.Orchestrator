using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindAttic.Orchestrator.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3697: the rendezvous registers nodes' presence until it lapses, shows each node only its own mesh's peers,
/// delivers punch signals to both sides, admits only certificates of a mesh it serves, and signs the address it observes.</summary>
public sealed class MeshRendezvousTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(75);
    private const string MeshA = "mesh-a", MeshB = "mesh-b";

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset now = now;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private static RendezvousCandidate Lan(string addr) => new("lan", addr);

    private static (RendezvousRegistry Registry, ManualClock Clock) NewRegistry()
    {
        var clock = new ManualClock(Now);
        return (new RendezvousRegistry(Ttl, clock), clock);
    }

    [Test]
    public void Register_KeepsKnownKindsOnly_AndFindReturnsIt()
    {
        var (registry, _) = NewRegistry();
        var presence = registry.Register(MeshA, "n1", [Lan("10.0.0.5:7445"), new("public", "203.0.113.9:40000"), new("bogus", "x:1"), Lan(" "), Lan("10.0.0.5:7445")], "cone");
        Assert.That(presence.Candidates.Select(c => c.Kind), Is.EqualTo(new[] { "lan", "public" }));
        Assert.That(registry.Find(MeshA, "n1"), Is.EqualTo(presence));
        Assert.That(registry.Find(MeshA, "n1")!.NatHint, Is.EqualTo("cone"));
    }

    [Test]
    public void Presence_ExpiresAfterTheTtl_UnlessRefreshed()
    {
        var (registry, clock) = NewRegistry();
        registry.Register(MeshA, "n1", [Lan("10.0.0.5:7445")], null);
        registry.Register(MeshA, "n2", [Lan("10.0.0.6:7445")], null);
        clock.Advance(TimeSpan.FromSeconds(50));
        registry.Register(MeshA, "n2", [Lan("10.0.0.6:7445")], null);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.That(registry.Find(MeshA, "n1"), Is.Null);
        Assert.That(registry.Find(MeshA, "n2"), Is.Not.Null);
        Assert.That(registry.Peers(MeshA, "n3").Select(p => p.NodeId), Is.EqualTo(new[] { "n2" }));
    }

    [Test]
    public void Peers_AreScopedToTheCallersMesh_AndLeaveOutTheCaller()
    {
        var (registry, _) = NewRegistry();
        registry.Register(MeshA, "a1", [Lan("10.0.0.1:1")], null);
        registry.Register(MeshA, "a2", [Lan("10.0.0.2:1")], null);
        registry.Register(MeshB, "b1", [Lan("10.0.0.3:1")], null);
        Assert.That(registry.Peers(MeshA, "a1").Select(p => p.NodeId), Is.EqualTo(new[] { "a2" }));
        Assert.That(registry.Peers(MeshB, "b1"), Is.Empty);
        Assert.That(registry.Punch(MeshA, "a1", "b1", TimeSpan.Zero), Is.Null, "a node can't punch toward another mesh's node");
    }

    [Test]
    public async Task Punch_DeliversASignalToBothSides_WithEachOthersCandidates()
    {
        var (registry, _) = NewRegistry();
        registry.Register(MeshA, "a1", [Lan("10.0.0.1:7445")], null);
        registry.Register(MeshA, "a2", [new("public", "198.51.100.2:5000")], "symmetric");
        var mine = registry.Punch(MeshA, "a1", "a2", TimeSpan.FromMilliseconds(500));
        Assert.That(mine, Is.Not.Null);

        var toPeer = await registry.TakeSignals(MeshA, "a2", TimeSpan.Zero);
        var toCaller = await registry.TakeSignals(MeshA, "a1", TimeSpan.Zero);
        Assert.That(toPeer, Has.Count.EqualTo(1));
        Assert.That(toCaller, Has.Count.EqualTo(1));
        Assert.That(toPeer[0].PeerNodeId, Is.EqualTo("a1"));
        Assert.That(toPeer[0].Candidates, Is.EqualTo(new[] { Lan("10.0.0.1:7445") }));
        Assert.That(toCaller[0].PeerNodeId, Is.EqualTo("a2"));
        Assert.That(toCaller[0].NatHint, Is.EqualTo("symmetric"));
        Assert.That(toPeer[0].SessionId, Is.EqualTo(toCaller[0].SessionId));
        Assert.That(toPeer[0].StartAt, Is.EqualTo(Now.AddMilliseconds(500)));
        Assert.That(await registry.TakeSignals(MeshA, "a2", TimeSpan.Zero), Is.Empty, "a signal is taken once");
    }

    [Test]
    public async Task TakeSignals_WaitsForAPunchThatArrivesLater()
    {
        var registry = new RendezvousRegistry(Ttl);
        registry.Register(MeshA, "a1", [Lan("10.0.0.1:1")], null);
        registry.Register(MeshA, "a2", [Lan("10.0.0.2:1")], null);
        var waiting = registry.TakeSignals(MeshA, "a2", TimeSpan.FromSeconds(10));
        Assert.That(waiting.IsCompleted, Is.False);
        registry.Punch(MeshA, "a1", "a2", TimeSpan.Zero);
        var signals = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(signals.Single().PeerNodeId, Is.EqualTo("a1"));
    }

    [Test]
    public void Punch_TowardAnUnregisteredOrLapsedPeer_IsRefused()
    {
        var (registry, clock) = NewRegistry();
        registry.Register(MeshA, "a1", [Lan("10.0.0.1:1")], null);
        registry.Register(MeshA, "a2", [Lan("10.0.0.2:1")], null);
        Assert.That(registry.Punch(MeshA, "a1", "nobody", TimeSpan.Zero), Is.Null);
        Assert.That(registry.Punch(MeshA, "a1", "a1", TimeSpan.Zero), Is.Null);
        clock.Advance(TimeSpan.FromSeconds(60));
        registry.Register(MeshA, "a1", [Lan("10.0.0.1:1")], null);
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.That(registry.Punch(MeshA, "a1", "a2", TimeSpan.Zero), Is.Null);
    }

    [Test]
    public void Snapshot_KeepsLiveRegistrationsAcrossARestart()
    {
        var file = Path.Combine(Path.GetTempPath(), "rendezvous-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var (registry, clock) = NewRegistry();
            registry.Register(MeshA, "a1", [Lan("10.0.0.1:1")], "cone");
            registry.Save(file);
            var restarted = new RendezvousRegistry(Ttl, clock);
            Assert.That(restarted.Load(file), Is.EqualTo(1));
            Assert.That(restarted.Find(MeshA, "a1")!.Candidates, Is.EqualTo(new[] { Lan("10.0.0.1:1") }));
            clock.Advance(Ttl + TimeSpan.FromSeconds(1));
            Assert.That(new RendezvousRegistry(Ttl, clock).Load(file), Is.Zero);
        }
        finally { File.Delete(file); }
    }

    private static (X509Certificate2 Root, X509Certificate2 Issuer) NewMesh()
    {
        using var rootKey = NodeKeys.Create();
        using var issuerKey = NodeKeys.Create();
        var root = MeshCa.CreateRoot(rootKey, Now);
        return (root, MeshCa.CreateIssuer(root, issuerKey, "ISSUER", Now));
    }

    [Test]
    public void Gate_AdmitsOnlyNodesOfAMeshItServes_AndNamesTheirMesh()
    {
        var served = NewMesh();
        var other = NewMesh();
        var gate = new RendezvousGate([served.Root]);
        using var key = NodeKeys.Create();
        var member = NodeCertificate.Issue(served.Issuer, new PublicKey(key), "NODE-1", MeshCa.MeshId(served.Root), Now);
        var stranger = NodeCertificate.Issue(other.Issuer, new PublicKey(key), "NODE-1", MeshCa.MeshId(other.Root), Now);

        var ok = gate.Check(member, [served.Issuer], out var meshId, Now.AddHours(1));
        Assert.That(ok.Ok, Is.True, ok.Reason);
        Assert.That(meshId, Is.EqualTo(MeshCa.MeshId(served.Root)));
        Assert.That(ok.NodeId, Is.EqualTo(NodeKeys.NodeId(key)));

        Assert.That(gate.Check(stranger, [other.Issuer], out meshId, Now.AddHours(1)).Ok, Is.False);
        Assert.That(meshId, Is.Null);
    }

    [Test]
    public void Echo_AnswerIsSigned_CarriesTheNonce_AndNeverOutgrowsTheRequest()
    {
        using var key = NodeKeys.Create();
        var request = ReflexiveEcho.Request(out var nonce);
        Assert.That(ReflexiveEcho.ReadRequest(request), Is.EqualTo(nonce));
        Assert.That(ReflexiveEcho.ReadRequest(request.AsSpan(0, 64)), Is.Null);

        foreach (var observed in new[] { new IPEndPoint(IPAddress.Parse("203.0.113.9"), 40000), new IPEndPoint(IPAddress.Parse("2001:db8::7"), 7446) })
        {
            var answer = ReflexiveEcho.Answer(nonce, observed, Now, key);
            Assert.That(answer.Length, Is.LessThanOrEqualTo(request.Length));
            Assert.That(ReflexiveEcho.ReadAnswer(answer, nonce, key, Now.AddSeconds(1), TimeSpan.FromSeconds(30)), Is.EqualTo(observed));
        }

        var good = ReflexiveEcho.Answer(nonce, new IPEndPoint(IPAddress.Parse("203.0.113.9"), 40000), Now, key);
        using var otherKey = NodeKeys.Create();
        Assert.That(ReflexiveEcho.ReadAnswer(good, nonce, otherKey, Now, TimeSpan.FromSeconds(30)), Is.Null, "signed by someone else");
        Assert.That(ReflexiveEcho.ReadAnswer(good, new byte[ReflexiveEcho.NonceSize], key, Now, TimeSpan.FromSeconds(30)), Is.Null, "another nonce");
        Assert.That(ReflexiveEcho.ReadAnswer(good, nonce, key, Now.AddMinutes(5), TimeSpan.FromSeconds(30)), Is.Null, "too old");
        var tampered = good.ToArray();
        tampered[30] ^= 1;
        Assert.That(ReflexiveEcho.ReadAnswer(tampered, nonce, key, Now, TimeSpan.FromSeconds(30)), Is.Null, "altered port");
    }
}
