using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3775: each ready leaf goes to a node with headroom within the login's share there, spread over every such node;
/// a leaf with an open prerequisite waits, a claimed one is placed nowhere, none is placed twice, and a node past its RAM or CPU
/// limit, stale or not admitting takes nothing.</summary>
public sealed class LeafPlacementTests
{
    private static readonly LeafPlacement.Limits Limits = new(MinFreeRamGb: 4, MaxCpuPercent: 90, FreshSeconds: 120);

    private static NodeCapacity Node(string machine, int slots, double ram = 16, double? cpu = 20, int? share = null,
        MemoryLevel level = MemoryLevel.Ok, int age = 5) => new(machine, ram, cpu, slots, level, age, share);

    private static LeafPlacement.Leaf Leaf(string id, params string[] openRequires) => new(id, openRequires);

    [Test]
    public void Ready_leaves_of_one_tree_spread_over_both_nodes()
    {
        var placed = LeafPlacement.Place([Leaf("T1"), Leaf("T2"), Leaf("T3"), Leaf("T4")], [Node("A", 4), Node("B", 4)], Limits);

        Assert.That(placed, Has.Count.EqualTo(4));
        Assert.That(placed.Values.Count(m => m == "A"), Is.EqualTo(2));
        Assert.That(placed.Values.Count(m => m == "B"), Is.EqualTo(2));
    }

    [Test]
    public void A_node_takes_no_more_than_its_headroom()
    {
        var placed = LeafPlacement.Place([Leaf("T1"), Leaf("T2"), Leaf("T3"), Leaf("T4")], [Node("A", 1), Node("B", 2)], Limits);

        Assert.That(placed.Values.Count(m => m == "A"), Is.EqualTo(1));
        Assert.That(placed.Values.Count(m => m == "B"), Is.EqualTo(2));
        Assert.That(placed.ContainsKey("T4"), Is.False);
    }

    [Test]
    public void The_logins_share_bounds_a_node_with_more_slots()
    {
        var placed = LeafPlacement.Place([Leaf("T1"), Leaf("T2"), Leaf("T3")], [Node("A", 10, share: 1), Node("B", 10, share: 0)], Limits);

        Assert.That(placed, Has.Count.EqualTo(1));
        Assert.That(placed["T1"], Is.EqualTo("A"));
    }

    [Test]
    public void A_leaf_waits_for_what_it_requires()
    {
        var placed = LeafPlacement.Place([Leaf("T1"), Leaf("T2", "T1"), Leaf("T3")], [Node("A", 4), Node("B", 4)], Limits);

        Assert.That(placed.Keys, Is.EquivalentTo(new[] { "T1", "T3" }));
    }

    [Test]
    public void A_claimed_leaf_is_placed_nowhere_and_none_twice()
    {
        var placed = LeafPlacement.Place([Leaf("T1"), Leaf("T2"), Leaf("T2")], [Node("A", 4), Node("B", 4)], Limits,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "t1" });

        Assert.That(placed.Keys, Is.EquivalentTo(new[] { "T2" }));
        Assert.That(placed.Values.Count(m => m == "A") + placed.Values.Count(m => m == "B"), Is.EqualTo(1));
    }

    [TestCase(2.0, 20.0, MemoryLevel.Ok, 5)]
    [TestCase(16.0, 95.0, MemoryLevel.Ok, 5)]
    [TestCase(16.0, 20.0, MemoryLevel.Tight, 5)]
    [TestCase(16.0, 20.0, MemoryLevel.Ok, 600)]
    public void A_node_over_its_limits_takes_nothing(double ram, double cpu, MemoryLevel level, int age)
    {
        var over = Node("A", 8, ram, cpu, level: level, age: age);

        Assert.That(LeafPlacement.Headroom(over, Limits), Is.Zero);
        var placed = LeafPlacement.Place([Leaf("T1"), Leaf("T2"), Leaf("T3")], [over, Node("B", 2)], Limits);
        Assert.That(placed.Values, Has.None.EqualTo("A"));
        Assert.That(placed, Has.Count.EqualTo(2));
    }

    [Test]
    public void Capacity_comes_from_the_nodes_row_and_its_share()
    {
        var row = new MeshResources.Row("Omni", DateTime.UtcNow, 7, 64L << 30, 24L << 30, 35, [], AdmissionLevel: MemoryLevel.Ok, AdmissionFits: 6);
        var node = NodeCapacity.From(row, new MeshPace.MachineShare("Omni", 1000, Subagents: 3, Demand: 4, Allowance: 5));

        Assert.That(node.RamFreeGb, Is.EqualTo(24).Within(0.001));
        Assert.That(node.FreeSlots, Is.EqualTo(6));
        Assert.That(node.ShareFree, Is.EqualTo(2));
        Assert.That(LeafPlacement.Headroom(node, Limits), Is.EqualTo(2));
    }
}
