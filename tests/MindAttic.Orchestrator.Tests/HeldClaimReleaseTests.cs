using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3140: while admission holds, a claim whose subagent hasn't started within ClaimStartGraceSeconds is released
/// so a peer with headroom claims it; one that started, or still within the grace, or on a node that admits, is kept.</summary>
public sealed class HeldClaimReleaseTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private static readonly MemoryReading Reading = new(2, 50, CommitCounted: false);
    private static readonly NodeVerdict Held = new(MemoryLevel.Tight, 0, "2 GB free", Reading);
    private static readonly NodeVerdict Full = new(MemoryLevel.Ok, 0, "room for none more", Reading);
    private static readonly NodeVerdict Admits = new(MemoryLevel.Ok, 3, "room for 3", Reading);
    private const int Grace = 300;

    private string dir = "";
    private JsonStore store = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-held-claim-" + Guid.NewGuid().ToString("N"));
        store = new JsonStore(Path.Combine(dir, "store"));
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static Assignment Claim(string id, int ageSeconds) =>
        new(id, "A", @"D:\W\A", "claude", Now.AddSeconds(-ageSeconds), Worktree: true) { Cli = 4242, CliSession = "s1" };

    private static SchedulePlan Plan(params string[] worked) =>
        new([], [], 1, 0, null, []) { Worked = [.. worked.Select(w => new WorkedTicket(w, "s1", null, "subagent"))] };

    [Test]
    public void Held_and_past_grace_is_released()
    {
        var old = Claim("A-T1", Grace + 1);
        Assert.That(HeldClaimRelease.Due([old], [], Held, Grace, Now), Is.EqualTo(new[] { old }), "RAM tight");
        Assert.That(HeldClaimRelease.Due([old], [], Full, Grace, Now), Is.EqualTo(new[] { old }), "ok, but room for none more");
    }

    [Test]
    public void Started_or_within_grace_is_kept()
    {
        Assert.That(HeldClaimRelease.Due([Claim("A-T1", Grace + 60)], ["A-T1"], Held, Grace, Now), Is.Empty, "its subagent started");
        Assert.That(HeldClaimRelease.Due([Claim("A-T2", Grace - 1)], [], Held, Grace, Now), Is.Empty, "still within the grace");
    }

    [Test]
    public void Nothing_is_released_while_admitting_without_a_verdict_or_with_the_grace_off()
    {
        var old = Claim("A-T1", Grace * 10);
        Assert.That(HeldClaimRelease.Due([old], [], Admits, Grace, Now), Is.Empty, "the node admits");
        Assert.That(HeldClaimRelease.Due([old], [], null, Grace, Now), Is.Empty, "no verdict (the guard off)");
        Assert.That(HeldClaimRelease.Due([old], [], Held, 0, Now), Is.Empty, "0 never releases");
    }

    [Test]
    public void Only_claims_are_released_never_a_background_agent()
    {
        var pilot = Claim("A-T1", Grace + 1) with { Pilot = 99, Log = @"D:\log.txt" };
        Assert.That(HeldClaimRelease.Due([pilot], [], Held, Grace, Now), Is.Empty);
    }

    [Test]
    public void Release_drops_the_unstarted_claim_from_the_store_and_keeps_the_started_one()
    {
        var unstarted = Claim("A-T1", Grace + 1);
        var started = Claim("A-T2", Grace + 1);
        var young = Claim("A-T3", 10);
        store.UpdateAssignments(all => all.AddRange([unstarted, started, young]));

        var released = HeldClaimRelease.Release(store, Plan("A-T2"), Held, new OrchestratorSettings { ClaimStartGraceSeconds = Grace }, Now);

        Assert.That(released.Select(a => a.TicketId), Is.EqualTo(new[] { "A-T1" }));
        Assert.That(store.LoadAssignments().Select(a => a.TicketId), Is.EquivalentTo(new[] { "A-T2", "A-T3" }));
        Assert.That(HeldClaimRelease.Describe(released[0], Held, Grace), Does.Contain("A-T1").And.Contain("300s"));
    }

    [Test]
    public void Release_keeps_everything_while_the_node_admits()
    {
        store.UpdateAssignments(all => all.Add(Claim("A-T1", Grace * 10)));
        var released = HeldClaimRelease.Release(store, Plan(), Admits, new OrchestratorSettings { ClaimStartGraceSeconds = Grace }, Now);
        Assert.That(released, Is.Empty);
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(1));
    }
}
