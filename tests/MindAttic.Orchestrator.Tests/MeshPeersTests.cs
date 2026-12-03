using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2567: what every dashboard shows about the mesh's other machines, from <c>mesh_members</c> and <c>mesh_claims</c>
/// on the database's clock: lost peers, peers that need an update, and orphaned claims with when they requeue.</summary>
public sealed class MeshPeersTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 14, 30, 0, DateTimeKind.Utc);

    private static MeshMembers.Member Member(string machine, DateTime lastSeen, int protocol = MeshClaims.Protocol) =>
        new(machine, protocol, "1", null, null, lastSeen, null);

    [Test]
    public void A_peer_quiet_past_the_window_is_lost_and_labelled_since_its_last_heartbeat()
    {
        var seen = Now.AddMinutes(-28);
        var view = MeshPeers.Build("rig", [Member("rig", Now), Member("laptop", seen), Member("box", Now.AddMinutes(-2))], [], Now, 600, 30, null);
        Assert.That(view.Peers.Select(p => p.Machine), Is.EqualTo(new[] { "laptop", "box" }), "this machine isn't its own peer");
        Assert.That(view.Find("laptop")!.Lost, Is.True);
        Assert.That(view.Find("laptop")!.Label, Is.EqualTo(MeshPeers.Unreachable("laptop", seen)));
        Assert.That(view.Find("box")!.Label, Is.Null);
    }

    [Test]
    public void A_live_peer_behind_the_newest_protocol_needs_update()
    {
        var view = MeshPeers.Build("rig", [Member("rig", Now, MeshClaims.Protocol + 1), Member("laptop", Now)], [], Now, 600, 30, null);
        Assert.That(view.Find("laptop")!.Label, Is.EqualTo("LAPTOP needs update"));
    }

    [Test]
    public void A_lapsed_claim_is_orphaned_and_requeues_a_grace_after_the_later_of_expiry_and_recovery()
    {
        var expired = Now.AddMinutes(-10);
        var claims = new[]
        {
            new MeshPeers.Claim("M.ORCH-T1", "laptop", 42, expired),
            new MeshPeers.Claim("M.ORCH-T2", "rig", 7, Now.AddMinutes(5)),
        };
        var view = MeshPeers.Build("rig", [Member("rig", Now)], claims, Now, 600, 30, null);
        var orphan = view.Orphans.Single();
        Assert.That(orphan.Ticket, Is.EqualTo("M.ORCH-T1"));
        Assert.That(orphan.FreesUtc, Is.EqualTo(expired.AddMinutes(30)));
        Assert.That(orphan.Label, Does.StartWith("M.ORCH-T1 orphaned on LAPTOP (CLI 42), requeues "));

        var recovered = Now.AddMinutes(-1);
        Assert.That(MeshPeers.Build("rig", [], claims, Now, 600, 30, recovered).Orphans.Single().FreesUtc, Is.EqualTo(recovered.AddMinutes(30)));
    }

    // M.ORCH-T2640: lost only when the heartbeat is stale and the gateway is unreachable too; never while this machine lags itself.
    [TestCase(false, null, false, MeshPeers.Reach.Fine)]
    [TestCase(true, false, false, MeshPeers.Reach.Lost)]
    [TestCase(true, null, false, MeshPeers.Reach.Lost)]
    [TestCase(true, true, false, MeshPeers.Reach.CutOff)]
    [TestCase(true, false, true, MeshPeers.Reach.Unsure)]
    [TestCase(true, true, true, MeshPeers.Reach.Unsure)]
    public void A_stale_peer_is_judged_by_its_gateway_and_this_machines_own_lag(bool stale, bool? gatewayAnswers, bool selfLate, MeshPeers.Reach expected)
    {
        var peer = new MeshPeers.Peer("laptop", MeshClaims.Protocol, Now.AddMinutes(-28), stale, false);
        Assert.That(MeshPeers.Judge(peer, gatewayAnswers, selfLate), Is.EqualTo(expected));
    }

    [Test]
    public void This_machine_is_late_when_its_own_heartbeat_is_past_the_window()
    {
        Assert.That(MeshPeers.SelfLate("rig", [Member("RIG", Now.AddMinutes(-11)), Member("laptop", Now)], Now, 600), Is.True);
        Assert.That(MeshPeers.SelfLate("rig", [Member("rig", Now.AddMinutes(-2))], Now, 600), Is.False);
        Assert.That(MeshPeers.SelfLate("rig", [Member("laptop", Now.AddHours(-1))], Now, 600), Is.False, "not a member yet");
    }
}
