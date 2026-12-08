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
    /// cluster isn't online across more than one machine, so a lone node reads nothing. A peer's reading published over a link
    /// (<see cref="Transport.CapacityBook"/>, M.ORCH-T3800) is taken over its <c>mesh_resources</c> row while fresh; the row is the
    /// fallback (no MindAttic link, as under Tailscale, or a stale one). The rows read none when the shared database can't be
    /// reached.</summary>
    public static Func<IReadOnlyList<NodeCapacity>>? PeersFor(OrchestratorSettings settings, MeshPace.ClusterUsage? cluster,
        MeshConfig? config = null, Transport.CapacityBook? links = null)
    {
        if (cluster is not { Online: true, Machines.Count: > 1 } || MeshResources.PeersFor(settings, config) is not { } peers) return null;
        var shares = cluster.Machines.Where(m => m.Demand > 0)
            .GroupBy(m => m.Machine, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var book = links ?? Transport.CapacityBook.Default;
        return () => Merge(peers(), book.Peers(), shares, settings.MeshPaceStaleSeconds, DateTime.UtcNow);
    }

    /// <summary>Each machine in <paramref name="shares"/>, from its freshest link reading no older than
    /// <paramref name="freshSeconds"/>, else from its row.</summary>
    public static IReadOnlyList<NodeCapacity> Merge(IEnumerable<MeshResources.Row> rows, IEnumerable<Transport.CapacityBook.Entry> linked,
        IReadOnlyDictionary<string, MeshPace.MachineShare> shares, int freshSeconds, DateTime nowUtc)
    {
        var fresh = linked.Select(e => e.Capacity(nowUtc)).Where(c => c.AgeSeconds <= freshSeconds && shares.ContainsKey(c.Machine))
            .GroupBy(c => c.Machine, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.MinBy(c => c.AgeSeconds)!, StringComparer.OrdinalIgnoreCase);
        return [.. fresh.Values.Select(c => c with { ShareFree = ShareFreeOf(shares[c.Machine]) }),
            .. rows.Where(r => shares.ContainsKey(r.Machine) && !fresh.ContainsKey(r.Machine)).Select(r => From(r, shares[r.Machine]))];
    }
}
