using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3156: next --claim asks <see cref="NodeAdmission"/>, as every other start does, so it hands out no more than
/// the node's admission verdict says fit, and none while it holds.</summary>
public sealed class AdmissionClaimTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private string dir = "";
    private JsonStore store = null!;
    private MemoryGuard? before;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-admission-claim-" + Guid.NewGuid().ToString("N"));
        store = new JsonStore(Path.Combine(dir, "store"));
        before = MemoryGuard.Shared;
    }

    [TearDown]
    public void TearDown()
    {
        MemoryGuard.Shared = before!;
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static readonly OrchestratorSettings Settings = new() { WorktreeRoot = @"D:\WT" };

    private static Ticket T(string id) => new(id, "2026-10-01", "fix", "open", $"summary of {id}", "");

    private SchedulePlan Planned()
    {
        var snap = new Snapshot(Now, [new RepoStatus("A", @"D:\W\A", RepoState.Dormant, [], [],
            [T("A-T1"), T("A-T2"), T("A-T3"), T("A-T4"), T("A-T5"), T("A-T6")], null, default)], []);
        return Scheduler.Plan(snap, new() { MaxConcurrentSessions = 6 }, store.LoadAssignments());
    }

    private (IReadOnlyList<Allocate.Handout> Handed, string? Why) Claim() =>
        Allocate.Next(Planned(), Settings, store, ["A"], 6, claim: true, Now, _ => "main");

    [Test]
    public void Next_claim_hands_out_no_more_than_admission_fits()
    {
        // Awake (100% used) with 6 GB free: room above the 4 GB hold line for a few, fewer than the 6 asked for.
        var reading = new MemoryReading(6, 50, CommitCounted: false);
        MemoryGuard.Shared = new MemoryGuard { Read = () => reading };
        var fits = NodeAdmission.Fits(reading, Settings);
        Assert.That(fits, Is.InRange(1, 5), "the reading leaves room for some, not all six");
        Assert.That(NodeAdmission.Admit(Settings, Now)!.Fits, Is.EqualTo(fits), "the claim and the verdict read the same");

        var (handed, why) = Claim();

        Assert.That(handed, Has.Count.EqualTo(fits), why);
        Assert.That(store.LoadAssignments(), Has.Count.EqualTo(fits), "only what fits is claimed");
    }

    [Test]
    public void Next_claim_hands_out_none_while_admission_holds()
    {
        MemoryGuard.Shared = new MemoryGuard { Read = () => new MemoryReading(3, 50, CommitCounted: false) };
        Assert.That(NodeAdmission.Admit(Settings, Now)!.Admits, Is.False);
        Assert.That(NodeAdmission.StartHeld(Settings), Does.StartWith("RAM is low"), "a CLI start is held by the same verdict");

        var (handed, why) = Claim();

        Assert.That(handed, Is.Empty);
        Assert.That(why, Does.StartWith("RAM is low"));
        Assert.That(store.LoadAssignments(), Is.Empty);
    }

    /// <summary>M.ORCH-T3142: held here, the answer names the peer whose fresh row says it has room, and how many it fits; a stale
    /// row and a held peer are left out.</summary>
    [Test]
    public void Next_claim_held_here_names_a_peer_with_room()
    {
        MemoryGuard.Shared = new MemoryGuard { Read = () => new MemoryReading(3, 50, CommitCounted: false) };
        static Mesh.MeshResources.Row Peer(string machine, int age, MemoryLevel level, int fits) =>
            new(machine, Now.AddSeconds(-age), age, 64L << 30, 32L << 30, 10, [], AdmissionLevel: level, AdmissionFits: fits);
        IReadOnlyList<Mesh.MeshResources.Row> peers =
        [
            Peer("Omni", 20, MemoryLevel.Ok, 6),
            Peer("Kepler", Settings.MeshPaceStaleSeconds + 60, MemoryLevel.Ok, 9),
            Peer("Vega", 20, MemoryLevel.Tight, 0),
        ];

        var (handed, why) = Allocate.Next(Planned(), Settings, store, ["A"], 6, claim: true, Now, _ => "main", meshPeers: () => peers);

        Assert.That(handed, Is.Empty);
        Assert.That(why, Does.StartWith("held here (").And.Contains("): Omni fits 6."));
        Assert.That(why, Does.Not.Contain("Kepler").And.Not.Contain("Vega"));
        Assert.That(store.LoadAssignments(), Is.Empty);
        Assert.That(Allocate.Next(Planned(), Settings, store, ["A"], 6, claim: true, Now, _ => "main", meshPeers: () => [peers[1], peers[2]]).Why,
            Does.StartWith("RAM is low"), "with no fresh peer with room it says what it always did");
    }
}
