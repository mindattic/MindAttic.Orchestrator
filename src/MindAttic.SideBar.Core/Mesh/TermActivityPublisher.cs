using MindAttic.SideBar.Activity;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Mesh;

/// <summary>
/// This machine's hosted CLIs' badges (<see cref="TermActivity"/>) worked out from the agent board (<see cref="AgentBoard.Build"/>),
/// the same rows the dashboard's own badges read (M.ORCH-T3336): the dashboard publishes them while it runs, and the daemon takes
/// over once the dashboard's copy is older than <see cref="TermActivity.FreshFor"/>, so the prompt queue (<see cref="PromptQueueDelivery"/>)
/// and the gateway's <c>GET /sessions</c> still know which CLI is idle with the dashboard closed.
/// </summary>
public sealed class TermActivityPublisher(string? path = null)
{
    private readonly string path = path ?? TermActivity.DefaultPath;

    /// <summary>The file's last-write time just after this publisher wrote it; null before it has. While the file still has it,
    /// nobody else (a dashboard) wrote since, so this publisher keeps it fresh.</summary>
    private DateTime? wroteUtc;

    /// <summary>The badge <paramref name="activity"/> with <paramref name="subagents"/> running and, from <paramref name="row"/> when
    /// known, the agent state behind it (M.ORCH-T2831): agent, CLI pid, Claude session (M.ORCH-T4292), model, ticket, context fill, and what it asks while asking.</summary>
    public static TermActivityEntry Entry(string activity, int subagents, AgentBoardRow? row)
    {
        var entry = new TermActivityEntry(activity, subagents);
        return row is null ? entry : entry with
        {
            Agent = row.Agent, CliPid = row.CliPid, SessionId = row.SessionId is { Length: > 0 } session ? session : null, Model = row.Model, Ticket = row.TicketId,
            ContextPercent = row.ContextPercent is { } p ? Math.Round(p, 1) : null,
            PacedUntilUtc = activity == TermActivity.Paced ? row.PacedUntilUtc : null,
            AskingText = activity == TermActivity.Asking ? row.AskingText : null,
            AskingId = activity == TermActivity.Asking ? row.AskingId : null,
            Goal = string.IsNullOrWhiteSpace(row.Goal) ? null : row.Goal,
            ClaimOnly = activity == TermActivity.Busy && row is { State: AgentState.Waiting, BackgroundJobs: 0, Subagents.Count: 0 },
        };
    }

    /// <summary>What <paramref name="row"/>'s CLI's badge reads: asking when blocked on the person, paced while the pace gate holds
    /// its turn (M.ORCH-T3515), busy as <c>orchestrator busy</c> judges it (<see cref="AgentBoardRow.IsBusy"/>), else idle.</summary>
    public static TermActivityEntry Of(AgentBoardRow row) =>
        Entry(row.Asking ? TermActivity.Asking : row.State == AgentState.HeldByPace ? TermActivity.Paced
            : row.IsBusy ? TermActivity.Busy : TermActivity.Idle, row.Subagents.Count, row);

    /// <summary>Each live hosted CLI's badge by its CliHost session id: the agent row whose claude.exe is the host's process or runs
    /// under it. A Launcher menu, an exited session and one no row matches yet are left out (unknown, never idle).</summary>
    public static IReadOnlyDictionary<string, TermActivityEntry> Build(
        IReadOnlyList<TermSessionRecord> sessions, IReadOnlyList<AgentBoardRow> agents, IReadOnlyDictionary<int, int> parents)
    {
        var map = new SortedDictionary<string, TermActivityEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
        {
            if (session.Exited || session.IsMenu || session.Id.Length == 0) continue;
            var row = agents.FirstOrDefault(a => a.CliPid is { } cli && (cli == session.HostPid || ProcessTree.IsAncestor(session.HostPid, cli, parents)));
            if (row is not null) map[session.Id] = Of(row);
        }
        return map;
    }

    /// <summary>Whether this publisher should write now: no dashboard has written within <see cref="TermActivity.FreshFor"/>, or the
    /// file is still the one this publisher last wrote.</summary>
    public bool Due(DateTime nowUtc)
    {
        if (!File.Exists(path)) return true;
        var at = File.GetLastWriteTimeUtc(path);
        return at == wroteUtc || nowUtc - at > TermActivity.FreshFor;
    }

    /// <summary>Writes the badges of this machine's hosted CLIs when <see cref="Due"/>; true when it wrote. Nothing is written when
    /// none is hosted and no file was published, so a machine that hosts nothing gets no file.</summary>
    public bool Publish(IReadOnlyList<AgentBoardRow> agents, DateTime nowUtc)
    {
        if (!Due(nowUtc)) return false;
        var sessions = TermSessions.Enumerate();
        if (sessions.Count == 0 && !File.Exists(path)) return false;
        var map = Build(sessions, agents, sessions.Count == 0 ? new Dictionary<int, int>() : ProcessTree.ParentMap());
        if (!TermActivity.Write(map, path)) return false;
        wroteUtc = File.GetLastWriteTimeUtc(path);
        return true;
    }
}
