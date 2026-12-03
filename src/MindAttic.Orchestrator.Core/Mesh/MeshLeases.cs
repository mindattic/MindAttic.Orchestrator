using Microsoft.Data.SqlClient;
using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Where the local claim paths (<c>orchestrator next --claim</c>, <c>orchestrator claim</c>) meet the shared mesh database
/// (M.ORCH-T2565), and the daemon's side of a claim's lease: renewing what this machine holds, releasing what it no longer works,
/// and the post-outage <c>recovered_at</c> mark. A machine with no mesh config gets nulls and no-ops: a mesh of one.
/// </summary>
public static class MeshLeases
{
    /// <summary>The check a claim path makes once its local claim is recorded: null when the shared database granted it to this
    /// CLI, else why not (held on another machine, or the database unreachable, when no claim may be made anywhere). Null itself
    /// when this machine isn't in a mesh.</summary>
    public static Func<QueueItem, string?>? ClaimFor(OrchestratorSettings settings, int? cli, string? session, string? login) =>
        MeshClaims.For(settings) is { } mesh ? item => Claim(mesh, item.Id, item.Repo, cli, session, login) : null;

    /// <summary>Claims <paramref name="ticket"/> in the shared database for this machine's CLI: null when granted, else why not.</summary>
    public static string? Claim(MeshClaims mesh, string ticket, string? repo, int? cli, string? session, string? login)
    {
        try
        {
            var grant = mesh.Claim(ticket, repo, cli, session, login);
            if (grant.Granted) return null;
            return $"{ticket} is claimed on {grant.Holder ?? "another machine"}" + (grant.HolderCli is { } c ? $" (CLI {c})" : "") +
                (grant.Expires is { } e ? $", its lease running to {e.ToLocalTime():HH:mm}" : "");
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            return $"the shared mesh database is unreachable ({ex.Message.Split('\n')[0].Trim()}), so no ticket is claimed on any machine until it's back";
        }
    }

    /// <summary>
    /// Brings <paramref name="repoPath"/>'s checkout up to date with origin's main line before a claimed ticket's work starts
    /// (M.ORCH-T2569: every machine pulls latest before taking on a ticket). Fetch, then a fast-forward; when the checkout has
    /// commits of its own and nothing uncommitted, a merge (aborted on conflict, which a clean tree undoes exactly). Local work
    /// is never discarded: changes in the way leave the checkout as it was, said in the returned line.
    /// </summary>
    public static string SyncCheckout(string repoPath)
    {
        if (Dispatcher.Git(repoPath, "fetch", "-q", "origin").Code != 0) return $"{repoPath}: couldn't fetch origin; working from what's here";
        var mainline = Dispatcher.Mainline(repoPath);
        if (Dispatcher.Git(repoPath, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim() != mainline)
            return $"{repoPath}: not on {mainline}; left as it is";
        if (Dispatcher.Git(repoPath, "merge-base", "--is-ancestor", $"origin/{mainline}", "HEAD").Code == 0)
            return $"{repoPath}: up to date with origin/{mainline}";
        if (Dispatcher.Git(repoPath, "merge", "--ff-only", "-q", $"origin/{mainline}").Code == 0)
            return $"{repoPath}: fast-forwarded to origin/{mainline}";
        if (Dispatcher.Git(repoPath, "status", "--porcelain", "--untracked-files=no").Output.Trim().Length > 0)
            return $"{repoPath}: behind origin/{mainline} with uncommitted changes in the way; left as it is (the landing merge brings it up)";
        if (Dispatcher.Git(repoPath, "merge", "--no-edit", "-q", $"origin/{mainline}").Code == 0)
            return $"{repoPath}: merged origin/{mainline}";
        Dispatcher.Git(repoPath, "merge", "--abort");
        return $"{repoPath}: merging origin/{mainline} conflicts with local commits; left as it was";
    }

    /// <summary>The daemon's lease keeper: every <c>ClaimLeaseMinutes / 3</c> it renews each claim this machine holds whose
    /// local assignment still stands, releases the rest, claims any local assignment the mesh doesn't have yet (made on a path
    /// that doesn't ask the mesh), and records this machine on <c>mesh_members</c>. After an outage it renews first, then sets
    /// <c>recovered_at</c>.</summary>
    public sealed class Keeper(Func<OrchestratorSettings, MeshClaims?>? meshFor = null)
    {
        private DateTime last = DateTime.MinValue;
        private bool down;

        /// <summary>Lines for the daemon's log: (warning, text).</summary>
        public IReadOnlyList<(bool Warn, string Line)> Tick(OrchestratorSettings settings, IReadOnlyList<Assignment> assignments, DateTime nowUtc, string? version)
        {
            var lines = new List<(bool, string)>();
            if ((meshFor ?? (s => MeshClaims.For(s)))(settings) is not { } mesh) return lines;
            if (nowUtc - last <TimeSpan.FromMinutes(mesh.LeaseMinutes / 3.0)) return lines;
            try
            {
                var held = mesh.HeldHere();
                foreach (var h in held)
                {
                    var mine = assignments.Any(a => a.TicketId.Equals(h.Ticket, StringComparison.OrdinalIgnoreCase) &&
                        ((h.Cli is { } c && a.Cli == c) || (h.Session is { } s && a.CliSession == s) || (h.Cli is null && h.Session is null)));
                    if (!mine) mesh.Release(h.Ticket, h.Generation);
                    else if (!mesh.Renew(h.Ticket, h.Generation))
                        lines.Add((true, $"mesh: lost the lease on {h.Ticket}; it was granted elsewhere, so this machine's work on it can't close it (commit or drop it)"));
                }
                var known = held.Select(h => h.Ticket).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var a in assignments.Where(a => a.IsClaim && !known.Contains(a.TicketId)))
                    if (Claim(mesh, a.TicketId, a.Repo, a.Cli, a.CliSession, a.Account) is { } refused)
                        lines.Add((true, $"mesh: {refused}; this machine's claim on it isn't exclusive"));
                mesh.Heartbeat(version);
                if (down)
                {
                    mesh.MarkRecovered();
                    lines.Add((false, "mesh: the shared database is back; claims renewed and recovered_at set, so no lapsed claim requeues before the grace"));
                }
                down = false;
                last = nowUtc;
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException)
            {
                if (!down) lines.Add((true, $"mesh: the shared database is unreachable ({ex.Message.Split('\n')[0].Trim()}); no new claims until it's back, running work carries on"));
                down = true;
                last = nowUtc;
            }
            return lines;
        }
    }
}
