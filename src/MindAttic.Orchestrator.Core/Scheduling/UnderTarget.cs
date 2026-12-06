using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Scheduling;

/// <summary>
/// The under-target warning (M.ORCH-T176): an hour before each 5-hour reset, and again at 30 minutes, when the window is
/// on course to end below <see cref="Percent"/> and no CLI has a ticket it would work, says how much would go unused, how
/// many tickets wait for your approval, which are too big for allocate to start before the reset (M.ORCH-T373) and where
/// /allocate is on. It only says so: it never starts or approves anything.
/// Each mark is said at most once per window.
/// </summary>
public sealed class UnderTarget
{
    /// <summary>Where a window should end; one on course to end below it is worth a word before the reset. The default of the
    /// <see cref="OrchestratorSettings.UnderTargetPercent"/> setting (M.ORCH-T3234), which is what the check reads.</summary>
    public const double Percent = OrchestratorSettings.DefaultUnderTargetPercent;

    /// <summary>How long before the reset each warning is due: the first an hour out, the second at 30 minutes.</summary>
    public static readonly TimeSpan[] Marks = [TimeSpan.FromHours(1), TimeSpan.FromMinutes(30)];

    private readonly HashSet<(DateTime EndUtc, TimeSpan Mark)> said = [];

    /// <summary>The Needs-you message due now, or null. <paramref name="allocateClis"/> is the CLIs /allocate is on in
    /// (by process id) and the repos each works (<see cref="Sessions.ContextCycler.AllocateClis"/>).</summary>
    public string? Check(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis, DateTime nowUtc)
    {
        if (snapshot.Utilization is not { Ended: false } u) return null;
        var left = u.EndUtc - nowUtc;
        if (left <= TimeSpan.Zero) return null;
        // The tightest mark it's inside: 45 minutes out is the hour's mark, 20 minutes out the half hour's.
        var due = Marks.Where(m => left <= m).OrderBy(m => m).FirstOrDefault();
        if (due == default || said.Contains((u.EndUtc, due))) return null;
        if (plan.Stopped || u.ProjectedEndPercent >= SchedulingTunables.UnderTargetPercent) return null;
        if (Workable(snapshot, plan, allocateClis).Count > 0) return null;

        said.Add((u.EndUtc, due));
        said.RemoveWhere(x => x.EndUtc < u.EndUtc);
        return Message(snapshot, plan, allocateClis, u, left);
    }

    /// <summary>The tickets some CLI would work now: open fixes not filed by automation and approved tickets, not claimed, blocked or already being
    /// worked, in a repo that has a CLI open or that /allocate works, and not estimated past what's left before the reset
    /// (M.ORCH-T373). A too-big one doesn't keep the warning quiet: allocate won't start it, so the window goes unused unless
    /// a person picks it up, which is what the warning is for; the message names them instead (<see cref="TooBig"/>).</summary>
    internal static IReadOnlyList<QueueItem> Workable(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis) =>
        [.. Candidates(snapshot, plan, allocateClis).Where(q => !q.TooBig)];

    /// <summary>The tickets a CLI could take but allocate won't start, being estimated past what's left before the reset:
    /// a person in an open CLI still can, or can split them.</summary>
    internal static IReadOnlyList<QueueItem> TooBig(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis) =>
        [.. Candidates(snapshot, plan, allocateClis).Where(q => q.TooBig)];

    private static IEnumerable<QueueItem> Candidates(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis)
    {
        var withCli = snapshot.Repos.Where(r => r.Hosts.Count > 0 || r.State != RepoState.Dormant).Select(r => r.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allocateed = allocateClis.Values.SelectMany(r => r).ToList();
        var worked = plan.Worked.Select(w => w.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An unapproved ticket stays in the queue while assigned; gone stale it waits for your yes, not for a CLI (M.ORCH-T393).
        return plan.Queue.Where(q => !q.IsAssigned && q.MayWork && q.BlockedBy.Count == 0 && q.RepoPath.Length > 0 && !worked.Contains(q.Id) &&
                                     (withCli.Contains(q.Repo) || Allocate.Named(allocateed, q.Repo)));
    }

    private static string Message(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis,
        Utilization u, TimeSpan left)
    {
        var shortBy = SchedulingTunables.UnderTargetPercent - Math.Max(0, u.ProjectedEndPercent);
        var tokens = snapshot.Budget is { BlockLimitIsPeak: false, BlockLimit: > 0 } b ? (long)(b.BlockLimit * shortBy / 100) : 0;
        var unused = $"{shortBy:0}% of the window" + (tokens > 0 ? $" (about {Formatting.Tokens(tokens)} tokens)" : "");
        var waiting = plan.AwaitingApproval.Count;
        var big = TooBig(snapshot, plan, allocateClis);
        var none = big.Count == 0 ? "it could work" : "allocate would start";
        var approval = waiting == 0
            ? $"No ticket waits for your approval, and no CLI has one {none}"
            : $"No CLI has a ticket {none}; {waiting} wait{(waiting == 1 ? "s" : "")} for your approval " +
              $"({Ids(plan.AwaitingApproval)}: tickets ticket approve <ID>)";
        if (big.Count > 0)
            approval += $". {big.Count} ({Ids(big)}) {(big.Count == 1 ? "is" : "are")} estimated past what's left before the reset, " +
                        $"so allocate won't start {(big.Count == 1 ? "it" : "them")}: a person in an open CLI still can, or split {(big.Count == 1 ? "it" : "them")}";
        var allocate = allocateClis.Count == 0
            ? "/allocate is off in every CLI"
            : "/allocate is on in " + string.Join("; ", allocateClis.OrderBy(c => c.Key).Select(c =>
                $"CLI {c.Key} for {string.Join(", ", c.Value.Select(r => r == Allocate.AllRepos ? "every repo" : r))}"));
        // The clock as every other note writes it, on any Windows language (M.ORCH-T405).
        return $"The 5-hour window resets at {Formatting.ResetTime(u.EndUtc, u.EndUtc - left)} (in {Math.Ceiling(left.TotalMinutes):0} min) and is on course to end at " +
               $"{u.ProjectedEndPercent:0}%, below {SchedulingTunables.UnderTargetPercent:0}%: {unused} would go unused. {approval}. {allocate}. Nothing is started or approved for you.";
    }

    private static string Ids(IReadOnlyList<QueueItem> items) =>
        string.Join(", ", items.Take(5).Select(q => q.Id)) + (items.Count > 5 ? ", ..." : "");

    // ── Acting on it (M.ORCH-T529) ──────────────────────────────────────────
    // On 2026-10-20 the pace projected ~65% against a 98% target while an /allocate CLI held two claimed tickets unstarted
    // (to avoid merge conflicts) until the user asked "shouldn't you open more subagents?". The warnings above only speak at
    // the hour and half-hour marks; these act every tick instead: the waker tells a CLI to start its idle claims
    // (AllocateWaker.TickClaims), the pace raises the allowance it shows (Pacer.UnderTarget), and when no /allocate CLI has
    // anything left to start, that is said once a window (CheckNoWork) and on the dashboard (NoWorkLine).

    /// <summary>Where the running window is on course to end, when that's under its pace target and new work may still start
    /// (not at the stop); null otherwise.</summary>
    public static double? Projected(Snapshot snapshot, SchedulePlan plan) =>
        snapshot.Utilization is { Ended: false } u && u.EndUtc > snapshot.TakenUtc && !plan.Stopped &&
        u.ProjectedEndPercent < u.TargetPercent ? Math.Max(0, u.ProjectedEndPercent) : null;

    /// <summary>The pace's subagent allowance has room for another one across every CLI.</summary>
    public static bool HasRoom(SchedulePlan plan) => plan.Pace?.SubagentAllowance is { } allowed && allowed > plan.Pace.Subagents &&
        plan.Pace.CoolOffPercent is null; // while the cool-off is on the abort gate fires on new starts (M.ORCH-T1253): no room

    /// <summary>The tickets an /allocate CLI could start now in the repos it works: open fixes not filed by automation and approved tickets nobody
    /// has, not blocked, not too big for what's left. A ticket outside every CLI's repos isn't counted: no CLI's repos are
    /// widened on its own.</summary>
    internal static IReadOnlyList<QueueItem> ForAllocate(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis)
    {
        var allocateed = allocateClis.Values.SelectMany(r => r).ToList();
        return [.. Candidates(snapshot, plan, allocateClis).Where(q => !q.TooBig && Allocate.Named(allocateed, q.Repo))];
    }

    private readonly HashSet<DateTime> saidNoWork = [];

    /// <summary>What the dashboard says while the window is on course to end under its target and no /allocate CLI has a
    /// ticket left to start, with the proposals waiting for your approval in their repos; null otherwise.</summary>
    public static string? NoWorkLine(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis)
    {
        if (allocateClis.Count == 0 || Projected(snapshot, plan) is not { } projected) return null;
        if (ForAllocate(snapshot, plan, allocateClis).Count > 0) return null;
        var allocateed = allocateClis.Values.SelectMany(r => r).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var theirs = plan.AwaitingApproval.Where(q => Allocate.Named(allocateed, q.Repo)).ToList();
        var elsewhere = plan.AwaitingApproval.Count - theirs.Count;
        var repos = string.Join(", ", allocateed.Select(r => r == Allocate.AllRepos ? "every repo" : r));
        return $"On course for {projected:0}%: no workable tickets left; approve some? /allocate ({repos}) has nothing left to start" +
               (theirs.Count > 0 ? $"; {theirs.Count} wait{(theirs.Count == 1 ? "s" : "")} for your approval there ({Ids(theirs)}: tickets ticket approve <ID>)"
                   : "; none waits for your approval there") +
               (elsewhere > 0 ? $"; {elsewhere} more in repos no /allocate works" : "") +
               ". Nothing is approved and no CLI's repos are widened for you.";
    }

    /// <summary><see cref="NoWorkLine"/> as a Needs-you alert, at most once per window.</summary>
    public string? CheckNoWork(Snapshot snapshot, SchedulePlan plan, IReadOnlyDictionary<int, IReadOnlyList<string>> allocateClis)
    {
        if (snapshot.Utilization is not { Ended: false } u || saidNoWork.Contains(u.EndUtc)) return null;
        if (NoWorkLine(snapshot, plan, allocateClis) is not { } line) return null;
        saidNoWork.Add(u.EndUtc);
        saidNoWork.RemoveWhere(e => e < u.EndUtc);
        return line;
    }
}
