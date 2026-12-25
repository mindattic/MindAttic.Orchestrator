using System.Globalization;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Activity;

/// <summary>One node's admission verdict: its level, how many more subagents fit (0 at any level past
/// <see cref="MemoryLevel.Ok"/>), why in a few words, and the reading it was judged on.</summary>
public sealed record NodeVerdict(MemoryLevel Level, int Fits, string Why, MemoryReading Reading)
{
    /// <summary>Whether one more CLI or subagent may start on this node now.</summary>
    public bool Admits => Level == MemoryLevel.Ok && Fits > 0;
}

/// <summary>
/// The one node admission check (M.ORCH-T3155, under M.ORCH-T3121): one verdict from free RAM, commit charge and the machine's
/// kernel handles, read together by one GetPerformanceInfo call. Heavy load is the goal, so every line here is a hard cutoff near
/// real exhaustion, never a throttle while there's room, and every line and per-subagent cost is a setting.
/// <para>Free RAM is judged as <see cref="MemoryGuard"/> always did: only once RAM in use reaches
/// <see cref="OrchestratorSettings.MemoryGuardStartPercent"/>, and the <see cref="OrchestratorSettings.MemoryTightCommitPercent"/>
/// commit lines with it only while the pagefile has a fixed size. Commit charge is also judged always, against the
/// <see cref="OrchestratorSettings.AdmissionCommitTightPercent"/> lines, below the start line and with a system-managed pagefile
/// too: on 12-04 commit ran out while the guard sat dormant. Kernel handles are judged always against
/// <see cref="OrchestratorSettings.AdmissionHandleTightCount"/> and the lines after it. Free RAM under
/// <see cref="OrchestratorSettings.MemoryReservePercent"/> of the total is judged always too, and holds new work only.</para>
/// <para>How many more fit is the least of the RAM, commit and handle fits at their per-subagent costs. <see cref="MemoryGuard"/>
/// keeps its hysteresis (up at once, down a step at a time) and judges each reading here.</para>
/// </summary>
public static class NodeAdmission
{
    /// <summary>The most subagents a fit ever reports, as "no limit from this resource".</summary>
    public const int Unbounded = 1000;

    /// <summary>The level <paramref name="r"/> reads at on its own, with the step-down margins or without, how many more
    /// subagents fit, and why.</summary>
    public static NodeVerdict Judge(MemoryReading r, OrchestratorSettings s, bool margin = false)
    {
        var (gb, pts, handles) = margin ? (s.MemoryResumeMarginGb, s.MemoryResumeMarginCommit, (double)s.AdmissionResumeMarginHandles) : (0.0, 0.0, 0.0);
        var level = MemoryLevel.Ok;
        var reasons = new List<string>();
        void Mark(MemoryLevel l, string why)
        {
            if (l == MemoryLevel.Ok) return;
            if (l > level) level = l;
            reasons.Add(why);
        }

        if (!r.Dormant(s))
        {
            Mark(Past(line => r.FreeGb < line + gb, s.MemoryTightGb, s.MemoryCriticalGb, s.MemoryEmergencyGb, out var ram), $"free RAM under {N(ram)} GB");
            if (r.CommitCounted)
                Mark(Past(line => r.CommitPercent >= line - pts, s.MemoryTightCommitPercent, s.MemoryCriticalCommitPercent, s.MemoryEmergencyCommitPercent, out var c),
                    $"commit past {N(c)}%");
        }
        // The reserve is judged always (M.ORCH-T5722): dormant until 98% used, the GB lines let new work take nearly all of the RAM.
        if (r.FreeGb < r.ReserveGb(s, margin)) Mark(MemoryLevel.Tight, $"free RAM under {N(s.MemoryReservePercent)}% ({N(r.ReserveGb(s))} GB)");
        Mark(Past(line => r.CommitPercent >= line - pts, s.AdmissionCommitTightPercent, s.AdmissionCommitCriticalPercent, s.AdmissionCommitEmergencyPercent, out var always),
            $"commit past {N(always)}%");
        if (r.Handles > 0)
            Mark(Past(line => r.Handles >= line - handles, s.AdmissionHandleTightCount, s.AdmissionHandleCriticalCount, s.AdmissionHandleEmergencyCount, out var h),
                $"handles past {h.ToString("N0", CultureInfo.InvariantCulture)}");

        var fits = level > MemoryLevel.Ok ? 0 : Fits(r, s);
        var why = reasons.Count == 0 ? r.Describe() : $"{r.Describe()}: {string.Join("; ", reasons.Distinct())}";
        return new(level, fits, why, r);
    }

    /// <summary>The worst of the three lines <paramref name="past"/> is true for (tight, critical, emergency), and that line.</summary>
    private static MemoryLevel Past(Func<double, bool> past, double tight, double critical, double emergency, out double line)
    {
        if (past(emergency)) { line = emergency; return MemoryLevel.Emergency; }
        if (past(critical)) { line = critical; return MemoryLevel.Critical; }
        line = tight;
        return past(tight) ? MemoryLevel.Tight : MemoryLevel.Ok;
    }

    private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>How many more subagents fit on the node: the least of <see cref="RamFits"/>, <see cref="CommitFits"/> and
    /// <see cref="HandleFits"/>, each at <paramref name="cost"/> (by default this machine's learned cost held to the min/max
    /// settings, or the configured one: <see cref="AgentCostLearning.Effective(OrchestratorSettings)"/>, M.ORCH-T3159).</summary>
    public static int Fits(MemoryReading r, OrchestratorSettings s, AgentCost? cost = null)
    {
        var c = cost ?? AgentCostLearning.Effective(s);
        return Math.Min(RamFits(r, s, c), Math.Min(CommitFits(r, s, c), HandleFits(r, s, c)));
    }

    /// <summary>How many more fit in free RAM above <see cref="OrchestratorSettings.MemoryTightGb"/> at
    /// <see cref="OrchestratorSettings.MemoryPerSubagentGb"/> each (or <paramref name="cost"/>'s RAM, learned); unbounded while
    /// the guard is dormant, but never more than fit above the reserve (<see cref="MemoryReading.ReserveGb"/>, M.ORCH-T5722).</summary>
    public static int RamFits(MemoryReading r, OrchestratorSettings s, AgentCost? cost = null)
    {
        var line = Math.Max(r.Dormant(s) ? 0 : s.MemoryTightGb, r.ReserveGb(s));
        return line <= 0 ? Unbounded : Count(r.FreeGb - line, (cost ?? AgentCostLearning.Effective(s)).RamGb);
    }

    /// <summary>How many more fit under the commit hold line in force (the always-judged
    /// <see cref="OrchestratorSettings.AdmissionCommitTightPercent"/>, or the fixed-pagefile
    /// <see cref="OrchestratorSettings.MemoryTightCommitPercent"/> while the guard is awake and it counts, whichever is lower)
    /// at <see cref="OrchestratorSettings.AdmissionPerSubagentCommitGb"/> each (or <paramref name="cost"/>'s commit, learned);
    /// unbounded when the commit limit is unknown.</summary>
    public static int CommitFits(MemoryReading r, OrchestratorSettings s, AgentCost? cost = null)
    {
        if (r.CommitLimitGb <= 0) return Unbounded;
        var line = s.AdmissionCommitTightPercent;
        if (r.CommitCounted && !r.Dormant(s)) line = Math.Min(line, s.MemoryTightCommitPercent);
        return Count(r.CommitLimitGb * line / 100 - r.CommitGb, (cost ?? AgentCostLearning.Effective(s)).CommitGb);
    }

    /// <summary>How many more fit under <see cref="OrchestratorSettings.AdmissionHandleTightCount"/> at
    /// <see cref="OrchestratorSettings.AdmissionPerSubagentHandles"/> each (or <paramref name="cost"/>'s handles, learned);
    /// unbounded when the handle count is unknown.</summary>
    public static int HandleFits(MemoryReading r, OrchestratorSettings s, AgentCost? cost = null) =>
        r.Handles <= 0 ? Unbounded : Count(s.AdmissionHandleTightCount - (double)r.Handles, (cost ?? AgentCostLearning.Effective(s)).Handles);

    private static int Count(double room, double each) =>
        (int)Math.Clamp(Math.Floor(room / (each > 0 ? each : 1)), 0, Unbounded);

    private static DateTime unboundedReadUtc = DateTime.MinValue;
    private static bool unbounded;
    private static readonly Lock pagefileGate = new();

    /// <summary>Reads this node now: free RAM, RAM in use, commit charge and limit, and kernel handles from one GetPerformanceInfo
    /// call (whether the pagefile is fixed is re-read every 10 minutes); a fresh <see cref="MemoryGuard.SimulatePath"/> figure
    /// stands in for free RAM. Null when Windows can't say.</summary>
    public static MemoryReading? ReadMachine()
    {
        var now = DateTime.UtcNow;
        bool fixedPagefile;
        lock (pagefileGate)
        {
            if (now - unboundedReadUtc > TimeSpan.FromMinutes(10))
            {
                unbounded = MachineHealth.PagefileUnbounded();
                unboundedReadUtc = now;
            }
            fixedPagefile = !unbounded;
        }
        if (MemoryGuard.Simulated(now) is { } fake) return new MemoryReading(fake, 0, CommitCounted: false, Simulated: true);
        if (MachineHealth.Performance() is not { } p) return null;
        var commit = p.CommitLimitGb <= 0 ? 0 : 100.0 * p.CommitGb / p.CommitLimitGb;
        // No commit limit (any OS but Windows, M.ORCH-T3955): judged by free RAM alone.
        return new MemoryReading(p.FreeGb, commit, CommitCounted: fixedPagefile && p.CommitLimitGb > 0, UsedPercent: p.UsedPercent,
            CommitGb: p.CommitGb, CommitLimitGb: p.CommitLimitGb, Handles: p.Handles, TotalGb: p.TotalGb);
    }

    /// <summary>This node's verdict now, judged raw (no hysteresis); null when the machine can't be read. The daemon's
    /// <see cref="MemoryGuard.Admit"/> carries the hysteresis.</summary>
    public static NodeVerdict? Now(OrchestratorSettings s) => ReadMachine() is { } r ? Judge(r, s) : null;

    /// <summary>The verdict every start asks (M.ORCH-T3156): next --claim, /allocate, the dashboard, CLI starts, branch builds and
    /// milestones all judge by this one, so none of them disagree. It is this process's <see cref="MemoryGuard.Shared"/> verdict,
    /// with its hysteresis; null while the guard is off or the machine can't be read.</summary>
    public static NodeVerdict? Admit(OrchestratorSettings s, DateTime nowUtc) => MemoryGuard.Shared.Admit(s, nowUtc);

    /// <summary>The same level as <see cref="Admit"/>, as the pace carries it (<see cref="MemoryState"/>); null while the guard is
    /// off or the machine can't be read.</summary>
    public static MemoryState? Observe(OrchestratorSettings s, DateTime nowUtc) => MemoryGuard.Shared.Observe(s, nowUtc);

    /// <summary>The last level judged, without reading again; null before the first.</summary>
    public static MemoryState? Last => MemoryGuard.Shared.Last;

    /// <summary>Why a new CLI or heavy job mayn't start on this node now, or null when <see cref="Admit"/> admits it: past
    /// <see cref="MemoryLevel.Ok"/>, or at ok with room for none more.</summary>
    public static string? StartHeld(OrchestratorSettings s) => Held(Admit(s, DateTime.UtcNow));

    /// <summary>Why <paramref name="v"/> holds a new start, or null when it admits one (or there's no verdict).</summary>
    public static string? Held(NodeVerdict? v) => v switch
    {
        null or { Admits: true } => null,
        { Level: > MemoryLevel.Ok } => $"RAM is low ({v.Reading.Describe()}): no new CLI starts until it recovers, so the machine doesn't page itself to a full disk.",
        _ => $"the node has room for no more ({v.Why}): no new CLI starts until some finish.",
    };
}
