using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Live;

/// <summary>One ready local drive's free space and the share of it in use (M.ORCH-T2169); <see cref="UsedPercent"/> is null when
/// it can't be read.</summary>
public sealed record DriveStat(string Root, double FreeGb, double? UsedPercent);

/// <summary>One mesh node's own RAM and CPU as its <c>mesh_resources</c> row says (M.ORCH-T2771), by machine: what the dashboard shows
/// for each node and what placing work across nodes reads. <see cref="CpuPercent"/> is null on a node's first reading.</summary>
public sealed record NodeHostStats(string Machine, DateTime MeasuredUtc, int AgeSeconds, long RamTotal, long RamFree, double? CpuPercent,
    MemoryLevel? AdmissionLevel = null, int? AdmissionFits = null)
{
    private const double Gb = 1024.0 * 1024 * 1024;

    /// <summary>The share of its RAM in use; null when it reported none.</summary>
    public double? RamUsedPercent => RamTotal > 0 ? 100.0 * (RamTotal - RamFree) / RamTotal : null;

    /// <summary>Its free RAM in GB.</summary>
    public double RamFreeGb => RamFree / Gb;

    /// <summary>Its total RAM in GB.</summary>
    public double RamTotalGb => RamTotal / Gb;

    public static NodeHostStats From(MeshResources.Row row) =>
        new(row.Machine, row.MeasuredUtc, row.AgeSeconds, row.RamTotal, row.RamFree, row.CpuPercent, row.AdmissionLevel, row.AdmissionFits);
}

/// <summary>The hostStats slice (M.ORCH-T3688): this machine's drives and RAM, the memory guard's state, the disk floor's hold, the
/// global /allocate switch, the members connected to this host, and every mesh node's RAM and CPU (<see cref="Nodes"/>, by machine;
/// empty outside a mesh). <see cref="DaemonRunning"/> is whether this machine's daemon holds its mutex (M.ORCH-T4088); null until a
/// host reads it.</summary>
public sealed record HostStatsSlice(IReadOnlyList<DriveStat> Drives, double? RamUsedPercent, double? RamFreeGb, MemoryState? Memory,
    bool AllocatePaused, DiskHold? DiskHold, IReadOnlyList<string> ConnectedMembers, IReadOnlyList<NodeHostStats> Nodes, bool? DaemonRunning = null)
{
    public static HostStatsSlice Empty { get; } = new([], null, null, null, false, null, [], []);
}
