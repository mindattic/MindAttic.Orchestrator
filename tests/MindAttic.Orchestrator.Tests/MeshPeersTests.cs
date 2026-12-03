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
}
