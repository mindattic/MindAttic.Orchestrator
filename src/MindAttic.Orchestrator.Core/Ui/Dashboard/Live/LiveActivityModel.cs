using MindAttic.Orchestrator.Activity;

namespace MindAttic.Orchestrator.Ui.Dashboard.Live;

/// <summary>A live CLI session with no ticket attributed yet (M.ORCH-T1519): its session, its repo, what it's doing now, and when it
/// started.</summary>
public sealed record LiveActivityRow(string SessionId, string Repo, string Summary, DateTime StartedUtc)
{
    /// <summary>Running past <see cref="LiveActivityModel.TicketlessFlagAfter"/> with no ticket (M.ORCH-T1520).</summary>
    public bool IsOverdue(DateTime nowUtc) => LiveActivityModel.IsOverdue(StartedUtc, nowUtc);

    public static LiveActivityRow From(AgentBoardRow row) => new(row.SessionId, row.Repo, LiveActivityModel.Summary(row), row.StartedUtc);
}

/// <summary>The activity slice (M.ORCH-T3688): every running session on a scope with no ticket attributed.</summary>
public sealed record LiveActivitySlice(IReadOnlyList<LiveActivityRow> Rows)
{
    public static LiveActivitySlice Empty { get; } = new([]);
}

/// <summary>
/// One scope's live, ticket-less activity (M.ORCH-T1519, M.ORCH-T3688): from each snapshot's agent board, every session actually
/// running (Working or HeldByPace) that still has no ticket, and once per session the ones that have run past
/// <see cref="TicketlessFlagAfter"/> with none (M.ORCH-T1520), for a UI to call out.
/// </summary>
public sealed class LiveActivityModel : IUiSliceSource
{
    /// <summary>How long a live session may run with no ticket before it's flagged (M.ORCH-T1520): long enough that reading or
    /// exploring to find the right ticket isn't flagged, short enough that work done without one doesn't sit unnoticed.</summary>
    public static readonly TimeSpan TicketlessFlagAfter = TimeSpan.FromMinutes(15);

    private readonly HashSet<string> flagged = new(StringComparer.Ordinal);
    private volatile LiveActivitySlice current = LiveActivitySlice.Empty;

    /// <summary>What the last <see cref="Sync"/> found.</summary>
    public LiveActivitySlice Current => current;

    /// <summary>Raised after <see cref="Sync"/>, on the caller's thread.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => Contract.OrchestratorStatePaths.Activity;

    object IUiSliceSource.Slice() => current;

    /// <summary>The sessions running with no ticket: Working or HeldByPace (one merely Waiting for you has already stopped).</summary>
    public static IReadOnlyList<AgentBoardRow> Untracked(IEnumerable<AgentBoardRow> agents) =>
        [.. agents.Where(a => a.TicketId is null && a.State is AgentState.Working or AgentState.HeldByPace)];

    /// <summary>What it's doing right now (its latest tool call in plain words), else its state's own detail.</summary>
    public static string Summary(AgentBoardRow row) => row.Doing is { Length: > 0 } doing ? doing : row.StateDetail;

    public static bool IsOverdue(DateTime startedUtc, DateTime nowUtc) => nowUtc - startedUtc >= TicketlessFlagAfter;

    /// <summary>The overdue flag's words: how long it has run with no ticket, and that every request needs one.</summary>
    public static string OverdueText(DateTime startedUtc, DateTime nowUtc) =>
        $"No ticket after {Formatting.Span(nowUtc - startedUtc)} - every request needs one";

    /// <summary>The "Working with no ticket" notice's words for <paramref name="repo"/>.</summary>
    public static string OverdueNotice(string repo) =>
        $"{repo}'s CLI has been running {Formatting.Span(TicketlessFlagAfter)}+ with no ticket attributed.";

    /// <summary>Takes a snapshot's agent board; returns the rows newly past <see cref="TicketlessFlagAfter"/>, each session once.</summary>
    public IReadOnlyList<LiveActivityRow> Sync(IEnumerable<AgentBoardRow> agents, DateTime nowUtc)
    {
        var untracked = Untracked(agents);
        var rows = untracked.Select(LiveActivityRow.From).ToList();
        current = new LiveActivitySlice(rows);
        Changed?.Invoke();
        var overdue = rows.Where(r => r.IsOverdue(nowUtc) && flagged.Add(r.SessionId)).ToList();
        flagged.IntersectWith(rows.Select(r => r.SessionId));
        return overdue;
    }
}
