using MindAttic.Orchestrator.Budget;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Cluster-wide pacing (M.ORCH-T2571, docs/MESH_ARCHITECTURE.md d): pure functions of the <c>mesh_burn</c> rows read, so every
/// peer computes the same pace per login and the same split of its subagent allowance without asking another. The newest meter
/// reading from any machine stands for the login (the meter is account-wide); burn and subagents are summed across machines.
/// </summary>
public static class MeshPace
{
    /// <summary>What the pacer knows of one login across the mesh: <see cref="Online"/> with the other machines' fresh rows, or
    /// offline with only how many machines were last seen running it.</summary>
    public sealed record View(bool Online, string Machine, IReadOnlyList<MeshBurn.Row> Others, int MachinesLastSeen);

    /// <summary>One machine's part of a login's cluster usage, for the dashboard (M.ORCH-T2572).</summary>
    public sealed record MachineShare(string Machine, double TokensPerMinute, int Subagents, int Demand, int? Allowance);

    /// <summary>A login's cluster total and each machine's share of it (M.ORCH-T2572); null <see cref="Online"/> = false when this
    /// machine paced it alone because the shared database couldn't be read.</summary>
    public sealed record ClusterUsage(bool Online, double TokensPerMinute, int Subagents, int? Allowance, IReadOnlyList<MachineShare> Machines);

    /// <summary>The rows published within <paramref name="staleSeconds"/> of the database's clock at the read: a machine quiet
    /// for longer stops counting.</summary>
    public static IEnumerable<MeshBurn.Row> Fresh(MeshBurn.Snapshot snapshot, int staleSeconds) =>
        snapshot.Rows.Where(r => snapshot.DbNowUtc - r.PublishedUtc <= TimeSpan.FromSeconds(staleSeconds));

    /// <summary>The machine order every peer uses: by machine id, case-insensitively, then exactly.</summary>
    public static readonly IComparer<string> Order = Comparer<string>.Create((a, b) =>
        StringComparer.OrdinalIgnoreCase.Compare(a, b) is var c && c != 0 ? c : StringComparer.Ordinal.Compare(a, b));

    /// <summary>
    /// Splits <paramref name="allowance"/> whole subagents between machines in proportion to their demand: each gets the floor of
    /// its exact share, and the units left over go one at a time to the largest remainders, ties broken by machine id. No demand
    /// anywhere weighs every machine alike. The same inputs give the same shares on any machine.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Split(int allowance, IEnumerable<(string Machine, int Demand)> demands)
    {
        var list = demands.GroupBy(d => d.Machine, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Machine: g.Key, Demand: Math.Max(0, g.Sum(x => x.Demand))))
            .OrderBy(d => d.Machine, Order).ToList();
        var shares = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (list.Count == 0) return shares;
        allowance = Math.Max(0, allowance);
        long total = list.Sum(d => (long)d.Demand);
        var weights = list.Select(d => total == 0 ? 1L : d.Demand).ToList();
        if (total == 0) total = list.Count;
        var remainders = new List<(int Index, long Remainder)>();
        var given = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var exact = allowance * weights[i];
            var floor = (int)(exact / total);
            shares[list[i].Machine] = floor;
            given += floor;
            remainders.Add((i, exact % total));
        }
        foreach (var (index, _) in remainders.OrderByDescending(r => r.Remainder).ThenBy(r => r.Index).Take(allowance - given))
            shares[list[index].Machine]++;
        return shares;
    }

    /// <summary>The newest meter reading any other machine published, as a <see cref="ReportedUsage"/> the pacer merges with its
    /// own (<see cref="ClaudeMeterProbe.Fresher"/>); null when none has one.</summary>
    public static ReportedUsage? NewestReading(IEnumerable<MeshBurn.Row> others) =>
        others.Where(r => r.ReadingUtc is not null && (r.FiveHourPercent is not null || r.WeekPercent is not null))
            .OrderByDescending(r => r.ReadingUtc).ThenBy(r => r.Machine, Order).FirstOrDefault() is { } n
            ? new ReportedUsage(
                n.FiveHourPercent is { } f && n.FiveHourResetUtc is { } fr ? new ReportedWindow(f, fr) : null,
                n.WeekPercent is { } w && n.WeekResetUtc is { } wr ? new ReportedWindow(w, wr) : null,
                n.ReadingUtc!.Value)
            : null;

    /// <summary>
    /// This machine's pace on a login once the cluster's is known: <paramref name="clusterPace"/> was computed on the summed
    /// subagents, so its allowance is the cluster's; it's split by demand and this machine keeps its own share, its own running
    /// subagents beside it. Spare sessions are what fits the sustainable rate after the whole cluster's burn.
    /// </summary>
    public static (Pace Pace, ClusterUsage Usage) Online(Pace clusterPace, View view, int localSubagents, int localDemand)
    {
        var otherTpm = view.Others.Sum(r => r.TokensPerMinute);
        var clusterTpm = clusterPace.RecentPerHour / 60 + otherTpm;
        var demands = view.Others.Select(r => (r.Machine, r.Demand)).Append((view.Machine, localDemand)).ToList();
        var shares = clusterPace.SubagentAllowance is { } total ? Split(total, demands) : null;
        int? Share(string m) => shares is null ? null : shares.TryGetValue(m, out var s) ? s : 0;
        var pace = clusterPace with { Subagents = localSubagents };
        if (shares is not null) pace = pace with { SubagentAllowance = Share(view.Machine) };
        if (clusterPace.PerSessionPerHour is > 0 and var per && otherTpm > 0)
            pace = pace with { SpareSessions = (int)Math.Floor((clusterPace.SustainablePerHour - clusterTpm * 60) / per) };
        var machines = view.Others.Select(r => new MachineShare(r.Machine, r.TokensPerMinute, r.Subagents, r.Demand, Share(r.Machine)))
            .Append(new MachineShare(view.Machine, clusterPace.RecentPerHour / 60, localSubagents, localDemand, Share(view.Machine)))
            .OrderBy(m => m.Machine, Order).ToList();
        return (pace, new ClusterUsage(true, clusterTpm, localSubagents + view.Others.Sum(r => r.Subagents), clusterPace.SubagentAllowance, machines));
    }

    /// <summary>
    /// This machine's pace on a login while the cluster's burn can't be read: its allowance divided by the machines last seen
    /// running the login, and new work stopped <paramref name="marginPercent"/> points below each cutoff (a login with no 5-hour
    /// window, the Ultra login, has only its weekly one). Errs toward stopping early, never toward passing a cutoff.
    /// </summary>
    public static Pace Offline(Pace pace, int machinesLastSeen, double? fiveHourPercent, double fiveHourStop, double? weekPercent,
        double weekStop, double marginPercent)
    {
        var machines = Math.Max(1, machinesLastSeen);
        if (pace.SubagentAllowance is { } a && machines > 1) pace = pace with { SubagentAllowance = a / machines };
        var margin = Math.Max(0, marginPercent);
        var fiveOver = fiveHourPercent is { } f && f >= fiveHourStop - margin;
        var weekOver = weekPercent is { } w && w >= weekStop - margin;
        if (pace.Stop || !(fiveOver || weekOver)) return pace;
        var which = fiveOver ? $"its 5-hour window at {fiveHourPercent:0}% (cutoff {fiveHourStop:0}%)" : $"its week at {weekPercent:0}% (cutoff {weekStop:0}%)";
        return pace with
        {
            Mode = PaceMode.Over,
            SessionCap = 0,
            SubagentAllowance = 0,
            Stop = true,
            Note = $"The shared mesh database can't be read, so this machine paces alone and stops {margin:0} points early: {which}.",
            AgentNote = "The mesh's usage can't be read and this login is near its cutoff: finish the current step and stop.",
        };
    }
}
