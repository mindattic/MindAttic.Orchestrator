using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using MindAttic.Tickets.Log;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>
/// M.ORCH-T3160: dozens placed across two nodes. Two fake nodes, each with its own store and its own <see cref="MemoryGuard"/>
/// over a fake reading whose commit charge and kernel handles rise with every agent started there, share one fake mesh lease
/// table. 40 approved tickets are all placed through <c>next --claim</c> (<see cref="Allocate.Next"/>), none over either
/// node's admission lines (<see cref="NodeAdmission"/>), and a node held with claims it hasn't started releases them
/// (<see cref="HeldClaimRelease"/>) so the other node claims them.
/// </summary>
public sealed class TwoNodePlacementTests
{
    private const int Tickets = 40;
    private static readonly DateTime T0 = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private string dir = "";
    private MemoryGuard? before;
    private DateTime clock;
    /// <summary>The shared mesh lease table: ticket to the node holding it.</summary>
    private readonly Dictionary<string, string> leases = new(StringComparer.OrdinalIgnoreCase);
    private OrchestratorSettings settings = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-two-nodes-" + Guid.NewGuid().ToString("N"));
        before = MemoryGuard.Shared;
        clock = T0;
        leases.Clear();
        // Learned costs off, so each agent costs the configured 1.5 GB of commit and 20,000 handles whatever this process learned.
        settings = new OrchestratorSettings
        {
            WorktreeRoot = Path.Combine(dir, "WT"), MaxConcurrentSessions = 100, AgentCostLearn = false, ClaimStartGraceSeconds = 300,
        };
    }

    [TearDown]
    public void TearDown()
    {
        MemoryGuard.Shared = before!;
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A fake node: a 100 GB commit limit with <see cref="BaseCommitGb"/> charged before any agent, plus
    /// <see cref="SpikeGb"/> from something else, plus each started agent's configured cost; half its RAM in use (the RAM side
    /// dormant, so commit and handles are what bind).</summary>
    private sealed class Node
    {
        public Node(string name, string dir, double baseCommitGb, OrchestratorSettings s)
        {
            Name = name;
            BaseCommitGb = baseCommitGb;
            settings = s;
            // Its own database: the per-test scratch one (MINDATTIC_ORCHESTRATOR_DB) would be shared by both nodes.
            var own = Path.Combine(dir, name);
            Directory.CreateDirectory(own);
            Store = new JsonStore(own, new OrchestratorDb(Path.Combine(own, "orchestrator.db")));
            Guard = new MemoryGuard { Read = () => Reading };
        }

        private readonly OrchestratorSettings settings;
        public string Name { get; }
        public double BaseCommitGb { get; }
        public double SpikeGb { get; set; }
        public JsonStore Store { get; }
        public MemoryGuard Guard { get; }
        public HashSet<string> Started { get; } = new(StringComparer.OrdinalIgnoreCase);

        public MemoryReading Reading
        {
            get
            {
                var commit = BaseCommitGb + SpikeGb + Started.Count * settings.AdmissionPerSubagentCommitGb;
                return new MemoryReading(32, commit, CommitCounted: false, UsedPercent: 50, CommitGb: commit, CommitLimitGb: 100,
                    Handles: 200_000 + (long)(Started.Count * settings.AdmissionPerSubagentHandles));
            }
        }
    }

    private static Ticket T(int n) => new($"A-T{n}", "2026-12-01", "feature", "open", $"summary of A-T{n}", "");

    private string RepoPath => Path.Combine(dir, "W", "A");

    /// <summary>Every ticket still open (none closes in this scenario), each approved.</summary>
    private Snapshot Snap()
    {
        var tickets = Enumerable.Range(1, Tickets).Select(T).ToList();
        return new Snapshot(clock, [new RepoStatus("A", RepoPath, RepoState.Dormant, [], [], tickets, null, default)], [])
        {
            Approved = tickets.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>The fake mesh grant: refused while the other node holds the ticket's lease, else leased to this one.</summary>
    private string? MeshClaim(Node n, QueueItem q)
    {
        if (leases.TryGetValue(q.Id, out var holder) && holder != n.Name) return $"{q.Id} is held by {holder} in the mesh";
        leases[q.Id] = n.Name;
        return null;
    }

    /// <summary>One <c>next --claim</c> on <paramref name="n"/>, judged by its own guard.</summary>
    private (IReadOnlyList<Allocate.Handout> Handed, string? Why) Claim(Node n, int? count)
    {
        MemoryGuard.Shared = n.Guard;
        var plan = Scheduler.Plan(Snap(), settings, n.Store.LoadAssignments());
        return Allocate.Next(plan, settings, n.Store, ["A"], count, claim: true, clock, _ => "main",
            stillOpen: (_, _) => true, openPrerequisites: (_, _) => [], meshClaim: q => MeshClaim(n, q));
    }

    /// <summary>Starts <paramref name="ids"/>' subagents on <paramref name="n"/>, its headroom falling with each, and checks
    /// the node is still inside every one of its lines.</summary>
    private void Start(Node n, Node other, IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            Assert.That(other.Started, Does.Not.Contain(id), $"{id} started on {other.Name} as well as {n.Name}");
            Assert.That(leases.GetValueOrDefault(id), Is.EqualTo(n.Name), $"{id} starts on {n.Name} only with its mesh lease");
            Assert.That(n.Started.Add(id), Is.True, $"{id} started twice on {n.Name}");
            AssertInsideLines(n);
        }
    }

    private void AssertInsideLines(Node n)
    {
        var r = n.Reading;
        Assert.That(NodeAdmission.Judge(r, settings).Level, Is.EqualTo(MemoryLevel.Ok), $"{n.Name} past a line with {n.Started.Count} running: {r.Describe()}");
        Assert.That(r.CommitPercent, Is.LessThan(settings.AdmissionCommitTightPercent), $"{n.Name}'s commit");
        Assert.That(r.Handles, Is.LessThan(settings.AdmissionHandleTightCount), $"{n.Name}'s handles");
    }

    /// <summary>The worked tickets for <see cref="HeldClaimRelease"/>: the node's started subagents.</summary>
    private SchedulePlan WithStarted(Node n) =>
        Scheduler.Plan(Snap(), settings, n.Store.LoadAssignments()) with
        {
            Worked = [.. n.Started.Select(id => new WorkedTicket(id, n.Name, "agent-" + id, "subagent"))],
        };

    [Test]
    public void Forty_approved_tickets_are_all_placed_across_two_nodes_none_over_either_nodes_lines()
    {
        var omni = new Node("Omni", dir, baseCommitGb: 40, settings);
        var kepler = new Node("Kepler", dir, baseCommitGb: 70, settings);
        var omniRoom = NodeAdmission.Fits(omni.Reading, settings);
        var keplerRoom = NodeAdmission.Fits(kepler.Reading, settings);
        Assert.That(keplerRoom, Is.LessThan(Tickets / 2), "Kepler alone can't take its half: headroom decides, not turns");
        Assert.That(omniRoom + keplerRoom, Is.GreaterThanOrEqualTo(Tickets), "the two together have room for all of them");

        // Each node claims a few at a time, as an /allocate CLI does, and starts them; its reading rises with each start.
        for (var round = 0; round < Tickets && omni.Started.Count + kepler.Started.Count < Tickets; round++)
            foreach (var (n, other) in new[] { (omni, kepler), (kepler, omni) })
            {
                clock = clock.AddMinutes(1);
                var (handed, why) = Claim(n, count: 4);
                Assert.That(handed.Count, Is.LessThanOrEqualTo(4), why);
                Start(n, other, handed.Select(h => h.Item.Id));
            }

        Assert.That(omni.Started.Count + kepler.Started.Count, Is.EqualTo(Tickets), "every ticket placed");
        Assert.That(omni.Started.Union(kepler.Started, StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(Tickets), "none placed twice");
        Assert.That(kepler.Started, Has.Count.EqualTo(keplerRoom), "Kepler filled to the room it had, no further");
        Assert.That(NodeAdmission.Fits(kepler.Reading, settings), Is.Zero, "its headroom fell to none as its agents started");
        Assert.That(omni.Started, Has.Count.EqualTo(Tickets - keplerRoom), "Omni took the rest");
        AssertInsideLines(omni);
        AssertInsideLines(kepler);

        // Full, Kepler is refused, not over-placed: the verdict every start asks says no room.
        clock = clock.AddMinutes(1);
        var (none, held) = Claim(kepler, count: 4);
        Assert.That(none, Is.Empty);
        Assert.That(held, Does.Contain("room for no more").Or.Contain("nothing else is ready").Or.Contain("already being worked"));
        Assert.That(omni.Store.LoadAssignments().Select(a => a.TicketId), Is.EquivalentTo(omni.Started), "Omni's claims are its own");
        Assert.That(kepler.Store.LoadAssignments().Select(a => a.TicketId), Is.EquivalentTo(kepler.Started), "Kepler's claims are its own");
        Assert.That(leases.Count(l => l.Value == "Omni"), Is.EqualTo(omni.Started.Count));
        Assert.That(leases.Count(l => l.Value == "Kepler"), Is.EqualTo(kepler.Started.Count));
    }

    [Test]
    public void A_held_nodes_unstarted_claims_move_to_the_other_node()
    {
        var omni = new Node("Omni", dir, baseCommitGb: 40, settings);
        var kepler = new Node("Kepler", dir, baseCommitGb: 40, settings);

        // Kepler takes a few and starts them.
        clock = clock.AddMinutes(1);
        var (first, why) = Claim(kepler, count: 4);
        Assert.That(first, Has.Count.EqualTo(4), why);
        Start(kepler, omni, first.Select(h => h.Item.Id));

        // Omni claims everything else it has room for, but only four of its subagents start before something else eats its
        // commit charge.
        clock = clock.AddMinutes(1);
        var omniRoom = NodeAdmission.Fits(omni.Reading, settings);
        var (claimed, claimWhy) = Claim(omni, count: null);
        Assert.That(claimed, Has.Count.EqualTo(Math.Min(omniRoom, Tickets - 4)), claimWhy);
        Assert.That(claimed.Select(h => h.Item.Id).Intersect(first.Select(h => h.Item.Id)), Is.Empty, "Kepler's leases are refused");
        Start(omni, kepler, claimed.Take(4).Select(h => h.Item.Id));
        var unstarted = claimed.Skip(4).Select(h => h.Item.Id).ToList();
        omni.SpikeGb = 50;

        // Held now, by the same verdict every start asks; within the grace nothing is released yet.
        clock = clock.AddMinutes(1);
        MemoryGuard.Shared = omni.Guard;
        var verdict = NodeAdmission.Admit(settings, clock);
        Assert.That(verdict, Is.Not.Null);
        Assert.That(verdict!.Admits, Is.False, verdict.Why);
        Assert.That(HeldClaimRelease.Release(omni.Store, WithStarted(omni), verdict, settings, clock), Is.Empty, "still within the grace");
        Assert.That(Claim(omni, count: null).Handed, Is.Empty, "a held node claims nothing");

        // Past the grace its unstarted claims are released, here and in the mesh; its started ones stay.
        clock = clock.AddSeconds(settings.ClaimStartGraceSeconds + 1);
        verdict = NodeAdmission.Admit(settings, clock);
        Assert.That(verdict!.Admits, Is.False, "still held");
        var released = HeldClaimRelease.Release(omni.Store, WithStarted(omni), verdict, settings, clock);
        Assert.That(released.Select(a => a.TicketId), Is.EquivalentTo(unstarted));
        Assert.That(omni.Store.LoadAssignments().Select(a => a.TicketId), Is.EquivalentTo(omni.Started), "the started ones are kept");
        foreach (var a in released) leases.Remove(a.TicketId); // HeldClaimRelease.ReleaseLease, against the fake mesh

        // Kepler, with room, claims them and starts them, none over its lines.
        clock = clock.AddMinutes(1);
        var (moved, movedWhy) = Claim(kepler, count: null);
        Assert.That(moved.Select(h => h.Item.Id), Is.EquivalentTo(unstarted), movedWhy);
        Start(kepler, omni, moved.Select(h => h.Item.Id));

        Assert.That(omni.Started.Count + kepler.Started.Count, Is.EqualTo(Tickets), "every ticket placed");
        Assert.That(omni.Started.Intersect(kepler.Started, StringComparer.OrdinalIgnoreCase), Is.Empty, "none placed twice");
        Assert.That(omni.Started, Has.Count.EqualTo(4));
        AssertInsideLines(kepler);
        Assert.That(leases.Where(l => l.Value == "Kepler").Select(l => l.Key), Is.EquivalentTo(kepler.Started));
        Assert.That(leases.Where(l => l.Value == "Omni").Select(l => l.Key), Is.EquivalentTo(omni.Started));
    }
}
