using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Which mesh node takes each ready level:task leaf (M.ORCH-T3775). A leaf is ready once nothing it requires is still open; each
/// goes, in the order given (the queue's), to the node with headroom that has been placed the fewest so far, so a tree's ready
/// leaves spread over every node with room, then to the one with the most headroom left, the most RAM free, and by machine id
/// (<see cref="MeshPace.Order"/>). A node's headroom is its free slots within what's left of the login's mesh share on it; a node
/// whose reading is stale, whose admission isn't ok, or that is short of RAM or over its CPU limit has none and takes nothing.
/// A leaf already claimed is placed nowhere, and none is placed twice: the claim then keeps any other node off it.
/// </summary>
public static class LeafPlacement
{
    /// <summary>The name this node goes by among the nodes placed on (its peers are named by their machine).</summary>
    public const string Here = ".";

    /// <summary>The bounds a node has to be within to take a leaf: at least <paramref name="MinFreeRamGb"/> free, at most
    /// <paramref name="MaxCpuPercent"/> CPU, measured within <paramref name="FreshSeconds"/>.</summary>
    public sealed record Limits(double MinFreeRamGb, double MaxCpuPercent, int FreshSeconds)
    {
        public static Limits Of(OrchestratorSettings settings) =>
            new(settings.MeshPlacementMinFreeRamGb, settings.MeshPlacementMaxCpuPercent, settings.MeshPaceStaleSeconds);
    }

    /// <summary>A leaf to place and the prerequisites (requires links) it still has open.</summary>
    public sealed record Leaf(string Id, IReadOnlyList<string> OpenRequires);

    /// <summary>How many more leaves <paramref name="node"/> may take: 0 when it's past any of <paramref name="limits"/>; an
    /// unknown RAM or CPU figure doesn't hold it.</summary>
    public static int Headroom(NodeCapacity node, Limits limits)
    {
        if (node.AgeSeconds > limits.FreshSeconds || node.AdmissionLevel is not MemoryLevel.Ok) return 0;
        if (node.RamFreeGb is { } free && free < limits.MinFreeRamGb) return 0;
        if (node.CpuPercent is { } cpu && cpu > limits.MaxCpuPercent) return 0;
        return Math.Max(0, Math.Min(node.FreeSlots, node.ShareFree ?? int.MaxValue));
    }

    /// <summary>Each ready, unclaimed leaf's node, by leaf id; a leaf no node has room for is left out.</summary>
    public static IReadOnlyDictionary<string, string> Place(IEnumerable<Leaf> leaves, IEnumerable<NodeCapacity> nodes, Limits limits,
        IReadOnlySet<string>? claimed = null)
    {
        var room = nodes.GroupBy(n => n.Machine, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Node: g.First(), Left: Headroom(g.First(), limits))).Where(n => n.Left > 0)
            .ToDictionary(n => n.Node.Machine, n => n, StringComparer.OrdinalIgnoreCase);
        var placed = room.Keys.ToDictionary(m => m, _ => 0, StringComparer.OrdinalIgnoreCase);
        var to = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var leaf in leaves)
        {
            if (to.ContainsKey(leaf.Id) || claimed?.Contains(leaf.Id) == true || leaf.OpenRequires.Count > 0) continue;
            var open = room.Values.Where(n => n.Left - placed[n.Node.Machine] > 0).ToList();
            if (open.Count == 0) break;
            var best = open.OrderBy(n => placed[n.Node.Machine]).ThenByDescending(n => n.Left - placed[n.Node.Machine])
                .ThenByDescending(n => n.Node.RamFreeGb ?? 0).ThenBy(n => n.Node.Machine, MeshPace.Order).First();
            placed[best.Node.Machine]++;
            to[leaf.Id] = best.Node.Machine;
        }
        return to;
    }
}
