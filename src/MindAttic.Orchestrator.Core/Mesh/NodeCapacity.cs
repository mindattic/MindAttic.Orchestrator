using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// What one mesh node can take on right now (M.ORCH-T3775): its free RAM, CPU load, free subagent slots (its admission's fits) and
/// admission level, how old that reading is, and what is left of the login's mesh share on it (<see cref="MeshPace.MachineShare"/>;
/// null when not known, which doesn't limit it). Read from the node's <c>mesh_resources</c> row (<see cref="MeshResources"/>).
/// </summary>
public sealed record NodeCapacity(string Machine, double? RamFreeGb, double? CpuPercent, int FreeSlots, MemoryLevel? AdmissionLevel,
    int AgeSeconds = 0, int? ShareFree = null)
{
    private const double Gb = 1024.0 * 1024 * 1024;

    /// <summary>A node's capacity from its <c>mesh_resources</c> row and its part of the login's cluster usage. A row with no fits
    /// (an older database) has no free slots.</summary>
    public static NodeCapacity From(MeshResources.Row row, MeshPace.MachineShare? share = null) =>
        new(row.Machine, row.RamFree / Gb, row.CpuPercent, Math.Max(0, row.AdmissionFits ?? 0), row.AdmissionLevel, row.AgeSeconds,
            ShareFreeOf(share));

    /// <summary>The subagents a machine's share of the login's allowance still has room for; null when its allowance isn't known.</summary>
    public static int? ShareFreeOf(MeshPace.MachineShare? share) =>
        share is { Allowance: { } allowance } ? Math.Max(0, allowance - share.Subagents) : null;

    /// <summary>The other nodes running <paramref name="cluster"/>'s login (a machine share with demand), each with its fresh
    /// capacity: the nodes a ready leaf may be placed on besides this one. Null when this machine isn't in a mesh or the login's
    /// cluster isn't online across more than one machine, so a lone node reads nothing. The read returns none when the shared
    /// database can't be reached.</summary>
    public static Func<IReadOnlyList<NodeCapacity>>? PeersFor(OrchestratorSettings settings, MeshPace.ClusterUsage? cluster,
        MeshConfig? config = null)
    {
        if (cluster is not { Online: true, Machines.Count: > 1 } || MeshResources.PeersFor(settings, config) is not { } peers) return null;
        var shares = cluster.Machines.Where(m => m.Demand > 0)
            .GroupBy(m => m.Machine, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return () => [.. peers().Where(r => shares.ContainsKey(r.Machine)).Select(r => From(r, shares[r.Machine]))];
    }
}
