using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Activity;

/// <summary>Where an agent on the board stands: working, waiting on you, or held back by the pace gate.</summary>
public enum AgentState
{
    /// <summary>Wrote to its transcript within the working window.</summary>
    Working,
    /// <summary>Stopped and waiting for you.</summary>
    Waiting,
    /// <summary>Working, but the pace gate is holding its tool calls back.</summary>
    HeldByPace,
}

/// <summary>One Claude CLI or allocate background agent at a glance: what it's on, how long, how it's
/// doing, what it's spent, and the subagents it has running right now.</summary>
public sealed record AgentBoardRow(
    string SessionId,
    string Repo,
    string? TicketId,
    string? TicketType,
    DateTime StartedUtc,
    DateTime LastActivityUtc,
    AgentState State,
    string StateDetail,
    bool IsAllocate,
    TokenUsage Tokens,
    IReadOnlyList<SubagentActivity> Subagents)
{
    /// <summary>Its latest tool call in plain words, and when.</summary>
    public string? Doing { get; init; }
    /// <summary>When it made the call <see cref="Doing"/> describes (UTC); null when not known.</summary>
    public DateTime? DoingAtUtc { get; init; }

    /// <summary>What its CLI bills, in words, and whether it's being restarted for the billing mode (M.ORCH-T436); null when unknown.</summary>
    public string? Billing { get; init; }

    /// <summary>The Claude login its CLI bills (M.ORCH-T606): its per-CLI login's email, or the global login's marked
    /// "(fallback)"; null when not known.</summary>
    public string? Login { get; init; }

    /// <summary>The per-CLI login its CLI runs on (its email, M.ORCH-T607), null on the global login: what its "Move to" menu leaves out.</summary>
    public string? OwnLogin { get; init; }

    /// <summary>Its claude.exe process id, as the context gate recorded it; null when not known.</summary>
    public int? CliPid { get; init; }

    /// <summary>The email behind <see cref="Login"/>'s name (M.ORCH-T614), for its tooltip; null when not known.</summary>
    public string? LoginEmail { get; init; }

    /// <summary>The tickets its CLI claimed for its subagents (<c>orchestrator next --claim</c>, M.ORCH-T532), in claim order:
    /// only its own, never another CLI's on the same repo.</summary>
    public IReadOnlyList<string> Claims { get; init; } = [];

    /// <summary>The Launcher tab its CLI runs in, for the card's "Go to tab" (M.ORCH-T619); null for a headless agent or when not known.</summary>
    public HostSession? Host { get; init; }

    /// <summary>Genuinely blocked on you (M.ORCH-T790): holding on a permission prompt or a question, or stopped for a /crossrepo
    /// or /allocate only you may type (<see cref="Sessions.ContextCycler.AskingSessions"/>). Not merely idle: a turn that
    /// simply ended isn't this.</summary>
    public bool Asking { get; init; }

    /// <summary>What it's asking while <see cref="Asking"/> (M.ORCH-T3495): the permission notification's message or the question it
    /// put, as the context gate kept it from the hook's own data (<see cref="Sessions.ContextCycler.AskingQuestions"/>); untrusted
    /// text, shown only as plain text. Null when not asking or nothing was kept.</summary>
    public string? AskingText { get; init; }
    /// <summary>Which question that is (<see cref="Sessions.AskedPrompt.Id"/>), so an answer reaches only it (M.ORCH-T5571).</summary>
    public string? AskingId { get; init; }

    /// <summary>How many background shells (a Bash or PowerShell call run in the background) its CLI has running now (M.ORCH-T1528,
    /// <see cref="Sessions.BackgroundJobs"/>): its turn may have ended, but its work hasn't.</summary>
    public int BackgroundJobs { get; init; }

    /// <summary>The condition of the <c>/goal</c> its CLI is running (M.ORCH-T1856, <see cref="TranscriptSession.Goal"/>): a long
    /// autonomous run that won't need you for a while, so its pane shows an infinity sign rather than the busy ring; null for none.</summary>
    public string? Goal { get; init; }

    /// <summary>The model its transcript last answered with (M.ORCH-T2831); null when not known.</summary>
    public string? Model { get; init; }

    /// <summary>How full its context is, 0-100, as its statusline last saved it (<see cref="Sessions.SessionContext.Percent"/>,
    /// M.ORCH-T2831); null when no statusline has said.</summary>
    public double? ContextPercent { get; init; }

    /// <summary>The agent its CLI runs as (<see cref="Sessions.SessionContext.Agent"/>, M.ORCH-T2831); null when started without one.</summary>
    public string? Agent { get; init; }

    /// <summary>While <see cref="State"/> is <see cref="AgentState.HeldByPace"/>, when its login's paced window resets (UTC,
    /// <see cref="Pace.ResetUtc"/>, M.ORCH-T3515); null otherwise or when not known.</summary>
    public DateTime? PacedUntilUtc { get; init; }

    /// <summary>Whether its CLI is busy, as <c>orchestrator busy</c> judges one (M.ORCH-T873): its turn running (or held by the
    /// pace gate), a subagent or a background job running, or an /allocate claim open. What the CLI's pane badge and its person's
    /// tab spin green for.</summary>
    public bool IsBusy => State is AgentState.Working or AgentState.HeldByPace || Subagents.Count > 0 || Claims.Count > 0 || BackgroundJobs > 0;
}

/// <summary>
/// Builds the agent board: every live Claude session (a Launcher tab or a headless allocate agent),
/// each with its running subagents nested under it. Pure projection over what <see cref="StatusAggregator"/>
/// already gathers; nothing here reads a file itself. Each CLI's row lists the tickets that CLI claimed (by the CLI process
/// <c>clis</c> maps its session to, or the session the claim recorded), so two CLIs on one repo each show only their own.
/// </summary>
public static class AgentBoard
{
    /// <summary>One row per Claude session on <paramref name="repos"/> (only those in <paramref name="live"/> when given), newest
    /// activity first, each with its subagents, claims, background jobs and pace-held state.</summary>
    public static IReadOnlyList<AgentBoardRow> Build(
        IReadOnlyList<RepoStatus> repos,
        Pace? pace,
        IReadOnlyList<Assignment> assignments,
        IReadOnlyList<SubagentActivity> subagents,
        TimeSpan workingWindow,
        DateTime nowUtc,
        IReadOnlyDictionary<string, bool>? live = null,
        IReadOnlyDictionary<string, int>? clis = null,
        IReadOnlySet<string>? asking = null,
        IReadOnlyDictionary<int, int>? background = null,
        IReadOnlyDictionary<string, Sessions.SessionContext>? contexts = null,
        IReadOnlyDictionary<string, Sessions.AskedPrompt>? asked = null)
    {
        var byParent = subagents.ToLookup(s => s.ParentSessionId, StringComparer.Ordinal);
        var byTicket = assignments.DistinctBy(a => a.TicketId, StringComparer.OrdinalIgnoreCase).ToDictionary(a => a.TicketId, StringComparer.OrdinalIgnoreCase);
        // Held only when the gate really holds its tool calls (a per-call delay, or the stop): Throttled or Coast alone
        // only cap new sessions, and every working CLI read Held by pace while running free (M.ORCH-T440). The stop holds
        // with pacing off too: it's written either way and the gate refuses every call (M.ORCH-T466).
        var paceHolding = pace is { Stop: true } || pace is { IsPaced: true, AgentDelaySeconds: > 0 };

        var rows = new List<AgentBoardRow>();
        foreach (var repo in repos)
        {
            foreach (var session in repo.Sessions)
            {
                if (session.Provider != Providers.Claude || session.SessionId.Length == 0) continue;
                // Given which CLIs are running, only theirs are on the board, and their own busy/idle says working or
                // waiting; without it (tests, a one-off read), a transcript written within the working window counts.
                bool working;
                if (live is null) working = nowUtc - session.LastWriteUtc <= workingWindow;
                else if (live.TryGetValue(session.SessionId, out var busy)) working = busy;
                else continue;
                var state = !working ? AgentState.Waiting : paceHolding ? AgentState.HeldByPace : AgentState.Working;
                // Its turn ended, but a background shell it started still runs (M.ORCH-T1528): working, not waiting on you.
                int? cliPid = clis is not null && clis.TryGetValue(session.SessionId, out var cp) ? cp : null;
                var jobs = cliPid is { } bp ? background?.GetValueOrDefault(bp) ?? 0 : 0;
                var detail = state switch
                {
                    AgentState.Waiting when jobs > 0 => jobs == 1 ? "1 background job running" : $"{jobs} background jobs running",
                    AgentState.Waiting => "Waiting for you",
                    AgentState.HeldByPace => pace!.Note,
                    _ => "Working",
                };

                var assignment = session.TicketId is { } tid ? byTicket.GetValueOrDefault(tid) : null;
                var started = assignment?.StartedUtc ?? (session.Events.Count > 0 ? session.Events[0].AtUtc : session.LastWriteUtc);

                // Its CLI's claims: made by its CLI process (any of its sessions, so a /clear keeps them), or in this session.
                var cli = cliPid;
                var claims = assignments.Where(a => a.IsClaim && ((cli is not null && a.Cli == cli) ||
                        (a.CliSession is not null && a.CliSession == session.SessionId)))
                    .Select(a => a.TicketId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                var context = contexts?.GetValueOrDefault(session.SessionId);
                rows.Add(new AgentBoardRow(
                    session.SessionId, repo.Name, session.TicketId, session.TicketType,
                    started, session.LastWriteUtc, state, detail,
                    assignment?.Pilot is not null, session.UsageToday,
                    [.. byParent[session.SessionId]]) { Doing = session.Doing, DoingAtUtc = session.DoingAtUtc, Claims = claims, CliPid = cli,
                      Asking = asking?.Contains(session.SessionId) == true,
                      AskingText = asking?.Contains(session.SessionId) == true ? asked?.GetValueOrDefault(session.SessionId)?.Text : null,
                      AskingId = asking?.Contains(session.SessionId) == true ? asked?.GetValueOrDefault(session.SessionId)?.Id : null, BackgroundJobs = jobs, Goal = session.Goal, Model = session.Model,
                      ContextPercent = context is { Percent: > 0 } ? context.Percent : null, Agent = context?.Agent,
                      PacedUntilUtc = state == AgentState.HeldByPace ? pace!.ResetUtc : null });
            }
        }
        return [.. rows.OrderByDescending(r => r.LastActivityUtc)];
    }
}
