using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Whether the CLI working a mesh claim is getting anywhere (M.ORCH-T2633, Chubby's session leases): the daemon renews a claim's
/// lease only while its CLI shows progress, so a hung CLI under a live daemon can't hold a ticket forever. Progress is any write
/// to a transcript working the ticket (output, tool calls and hook events all land there), its subagents' events, a background
/// agent's log, or a commit naming the ticket. A Launcher tab merely being open is not progress: that is what a hung CLI looks like.
/// </summary>
public static class LeaseProgress
{
    /// <summary>The last sign of progress on <paramref name="a"/>, never earlier than its start. Git is asked for a commit only
    /// when nothing newer than <paramref name="quietSinceUtc"/> was found without it.</summary>
    public static DateTime LastUtc(Assignment a, Snapshot snapshot, DateTime quietSinceUtc, Func<Assignment, DateTime?>? lastCommit = null)
    {
        var last = a.StartedUtc;
        var byFolder = TicketActivity.ByFolder(a, snapshot);
        foreach (var repo in snapshot.Repos)
            foreach (var s in repo.Sessions)
            {
                if (s.LastWriteUtc > last && (TicketActivity.Works(s.Cwd, s.TicketId, a, byFolder)
                    || (a.CliSession is { } own && own.Equals(s.SessionId, StringComparison.OrdinalIgnoreCase))))
                    last = s.LastWriteUtc;
                foreach (var t in s.TicketedSubagents)
                    if (t.Events.Count > 0 && t.Events[^1].AtUtc > last && t.Tickets.Any(id => TicketActivity.Works(t.Cwd, id, a, byFolder)))
                        last = t.Events[^1].AtUtc;
            }
        if (a.Log is { Length: > 0 } log)
        {
            try { if (File.Exists(log) && File.GetLastWriteTimeUtc(log) is var at && at > last) last = at; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (last <= quietSinceUtc && (lastCommit ?? LastCommitUtc)(a) is { } commit && commit > last) last = commit;
        return last;
    }

    /// <summary>When the newest commit on <paramref name="a"/>'s checkout naming its ticket was made; null when none or git can't say.</summary>
    public static DateTime? LastCommitUtc(Assignment a)
    {
        if (string.IsNullOrEmpty(a.Directory) || !Directory.Exists(a.Directory)) return null;
        var (code, output) = Dispatcher.Git(a.Directory, "log", "-1", "--format=%ct", "--fixed-strings", $"--grep={a.TicketId}",
            $"--since={a.StartedUtc:yyyy-MM-ddTHH:mm:ssZ}");
        return code == 0 && long.TryParse(output.Trim(), out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
    }

    /// <summary>Why <paramref name="a"/>'s lease is no longer renewed, or null to renew it: past <paramref name="maxHours"/> since its
    /// work started, or no progress since <paramref name="lastProgressUtc"/> for <paramref name="progressMinutes"/>. Zero turns either off.</summary>
    public static string? Stall(Assignment a, DateTime lastProgressUtc, DateTime nowUtc, int progressMinutes, int maxHours)
    {
        if (maxHours > 0 && nowUtc - a.StartedUtc >= TimeSpan.FromHours(maxHours))
            return $"its work started {a.StartedUtc.ToLocalTime():ddd HH:mm}, past the {maxHours} h lease cap (MeshMaxLeaseHours)";
        if (progressMinutes > 0 && nowUtc - lastProgressUtc >= TimeSpan.FromMinutes(progressMinutes))
            return $"its CLI has shown no progress since {lastProgressUtc.ToLocalTime():HH:mm} (no output, hook event or commit in {progressMinutes} min, MeshLeaseProgressMinutes)";
        return null;
    }

    /// <summary>The check the daemon's lease pass makes on each claim it would renew: why not, or null to renew.</summary>
    public static Func<Assignment, string?> For(OrchestratorSettings settings, Snapshot snapshot, Func<DateTime>? clock = null) => a =>
    {
        var now = (clock ?? (() => DateTime.UtcNow))();
        var quietSince = now - TimeSpan.FromMinutes(Math.Max(0, settings.MeshLeaseProgressMinutes));
        return Stall(a, settings.MeshLeaseProgressMinutes > 0 ? LastUtc(a, snapshot, quietSince) : now, now,
            settings.MeshLeaseProgressMinutes, settings.MeshMaxLeaseHours);
    };
}
