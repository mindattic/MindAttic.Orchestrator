using MindAttic.Orchestrator.Activity;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Scheduling;

/// <summary>
/// A held node leaves work to its peers (M.ORCH-T3140): while <see cref="NodeAdmission"/> holds new starts here, a ticket this
/// machine claimed whose subagent hasn't started within <see cref="OrchestratorSettings.ClaimStartGraceSeconds"/> is released,
/// its local assignment and its mesh lease, so a peer with headroom claims it. A claim whose subagent started (seen in
/// <see cref="SchedulePlan.Worked"/>) is never released this way.
/// </summary>
public static class HeldClaimRelease
{
    /// <summary>The claims to release: none while <paramref name="verdict"/> admits (or there's none) or the grace is 0; else each
    /// claim no subagent is seen on (<paramref name="worked"/>) made at least the grace ago.</summary>
    internal static IReadOnlyList<Assignment> Due(IEnumerable<Assignment> assignments, IEnumerable<string> worked, NodeVerdict? verdict,
        int graceSeconds, DateTime nowUtc)
    {
        if (graceSeconds <= 0 || NodeAdmission.Held(verdict) is null) return [];
        var started = worked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var grace = TimeSpan.FromSeconds(graceSeconds);
        return [.. assignments.Where(a => a.IsClaim && !started.Contains(a.TicketId) && nowUtc - a.StartedUtc >= grace)];
    }

    /// <summary>Releases the claims <see cref="Due"/> names from <paramref name="store"/>'s assignments (each as it was, so one
    /// claimed again meanwhile stays) and clears who works each; returns those released, for the caller to log and to release
    /// their mesh leases (<see cref="ReleaseLease"/>).</summary>
    public static IReadOnlyList<Assignment> Release(JsonStore store, SchedulePlan plan, NodeVerdict? verdict, OrchestratorSettings settings,
        DateTime nowUtc, Func<string, string?>? workspaceOf = null)
    {
        var due = Due(store.LoadAssignments(), plan.Worked.Select(w => w.TicketId), verdict, settings.ClaimStartGraceSeconds, nowUtc);
        if (due.Count == 0) return [];
        var released = new List<Assignment>();
        store.UpdateAssignments(all =>
        {
            foreach (var a in due)
                if (all.RemoveAll(x => x.TicketId == a.TicketId && x.StartedUtc == a.StartedUtc && x.Cli == a.Cli && x.IsClaim) > 0) released.Add(a);
        });
        foreach (var a in released)
            if (workspaceOf?.Invoke(a.Repo) is { } root) Tickets.TicketWorking.Clear(root, a.TicketId);
        return released;
    }

    /// <summary>Gives up this machine's mesh lease on <paramref name="claim"/>'s ticket (the row its CLI or session holds); false
    /// when this machine holds none for it.</summary>
    public static bool ReleaseLease(MeshClaims mesh, Assignment claim)
    {
        var held = mesh.HeldHere().FirstOrDefault(h => h.Ticket.Equals(claim.TicketId, StringComparison.OrdinalIgnoreCase) &&
            ((h.Cli is { } c && claim.Cli == c) || (h.Session is { } s && claim.CliSession == s) || (h.Cli is null && h.Session is null)));
        return held is not null && mesh.Release(held.Ticket, held.Generation);
    }

    /// <summary>The line the daemon logs for a released claim.</summary>
    public static string Describe(Assignment a, NodeVerdict? verdict, int graceSeconds) =>
        $"held claim: released {a.TicketId} in {a.Repo}" + (a.Cli is { } c ? $" (CLI {c})" : "") +
        $": no subagent started on it within {graceSeconds}s while this node holds new starts ({verdict?.Why ?? "no room"}), " +
        "so a machine with room claims it";
}
