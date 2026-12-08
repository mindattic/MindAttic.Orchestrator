using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Work;

/// <summary>A repo's card in the Repos view: its name, folder ("" for none), state, open tickets, today's tokens ("1.2M", "" at
/// none), the card's state in words, its one-line subtitle and the detail pane's headline.</summary>
public sealed record RepoTileEntry(
    string Name,
    string Path,
    RepoState State,
    int OpenTickets,
    long TokensToday,
    string TokensText,
    string StateLabel,
    string Subtitle,
    string Headline);

/// <summary>One ticket of the cross-repo queue as the repos slice publishes it: its id, repo, rank, whether a CLI claimed it,
/// whether the scheduler proposes it next (and why) and its status line.</summary>
public sealed record QueueRowEntry(string Id, string Repo, int Rank, bool IsAssigned, bool IsNext, string Reason, string Status);

/// <summary>The repos slice: every repo's card and the queue every tab shows.</summary>
public sealed record ReposSlice(IReadOnlyList<RepoTileEntry> Repos, IReadOnlyList<QueueRowEntry> Queue)
{
    public static ReposSlice Empty { get; } = new([], []);
}

/// <summary>
/// The Repos view's and queue's words (M.ORCH-T3687, from the WPF repo tiles and queue rows): pure, from a repo's status or a
/// queue item and the time it's read at.
/// </summary>
public static class RepoTiles
{
    /// <summary>The card's state in words: "Working", "Needs you", "Has tickets" or "Quiet".</summary>
    public static string StateLabel(RepoState state, int openTickets) => state switch
    {
        RepoState.Working => "Working",
        RepoState.Waiting => "Needs you",
        _ => openTickets > 0 ? "Has tickets" : "Quiet",
    };

    /// <summary>One line that says what you'd want to know before clicking; empty with no status yet.</summary>
    public static string Subtitle(RepoStatus? status, DateTime nowUtc)
    {
        if (status is null) return "";
        var parts = new List<string>();
        var open = status.OpenTickets.Count;
        if (open > 0) parts.Add(open == 1 ? "1 open ticket" : $"{open} open tickets");
        if (status.Hosts.Count > 0)
            parts.Add(string.Join(", ", status.Hosts.GroupBy(h => h.Provider).Select(g => g.Count() == 1 ? $"{g.Key} tab" : $"{g.Count()} {g.Key} tabs")));
        if (status.LastActivityUtc is { } last) parts.Add(Formatting.Ago(last, nowUtc));
        return parts.Count == 0 ? "No activity on record" : string.Join(" · ", parts);
    }

    /// <summary>The detail pane's headline: what the repo is doing and for how long.</summary>
    public static string Headline(RepoStatus? status, DateTime nowUtc)
    {
        var since = status?.LastActivityUtc is { } last ? Formatting.Span(nowUtc - last) : null;
        return (status?.State ?? RepoState.Dormant) switch
        {
            RepoState.Working => "An agent is working right now.",
            RepoState.Waiting when since is not null && since != "now" => $"Waiting on you for {since}.",
            RepoState.Waiting => "A session is open and waiting on you.",
            // Under a minute Span says "now", which read "now ago" (M.ORCH-T463).
            _ when since == "now" => "Quiet. Last agent activity just now.",
            _ when since is not null => $"Quiet. Last agent activity {since} ago.",
            _ => "No agent activity on record.",
        };
    }

    /// <summary><paramref name="search"/> is blank, or found (any case) in the repo's name or an open ticket's id or summary.</summary>
    public static bool Matches(string name, RepoStatus? status, string search) =>
        string.IsNullOrWhiteSpace(search) ||
        name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        (status?.OpenTickets.Any(t => t.Id.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                       t.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false);

    /// <summary>The card for <paramref name="status"/> as of <paramref name="nowUtc"/>.</summary>
    public static RepoTileEntry Of(RepoStatus status, DateTime nowUtc)
    {
        var tokens = status.UsageToday.Total;
        return new(status.Name, status.Path, status.State, status.OpenTickets.Count, tokens, tokens == 0 ? "" : Formatting.Tokens(tokens),
            StateLabel(status.State, status.OpenTickets.Count), Subtitle(status, nowUtc), Headline(status, nowUtc));
    }

    /// <summary>Whether <paramref name="a"/> has a worktree of its own: only one made before M.ORCH-T1122, in a folder named after its
    /// ticket (&lt;root&gt;\&lt;repo&gt;\&lt;ticket&gt;); every ticket since is worked in its repo's own checkout on main.</summary>
    public static bool OldWorktree(Assignment a) =>
        a.Worktree && System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(a.Directory)).Equals(a.TicketId, StringComparison.OrdinalIgnoreCase);

    /// <summary>A queue row's status line: the move holding it (<paramref name="movingText"/>, null when it isn't moving), what
    /// blocks it, who's working it, or why it's next or waiting.</summary>
    public static string QueueStatus(QueueItem item, string? movingText, Proposal? proposal, string? delegation, DateTime nowUtc) => movingText ?? item switch
    {
        { BlockedBy.Count: > 0 } => $"Waits for {string.Join(", ", item.BlockedBy)}",
        { IsStale: true } => $"Stale: quiet {Formatting.Ago(item.StaleSinceUtc, nowUtc)}",
        { TooBig: true } => $"Too big for what's left ({item.Estimate}): split it or wait for the reset",
        { Assignment: { } a } => $"{a.Provider} since {Formatting.Ago(a.StartedUtc, nowUtc)}{(OldWorktree(a) ? " · old worktree" : "")}" +
            // Weekly-aware pacing sent it to another login (M.ORCH-T666): redelegated, or fell back to the fallback login.
            (delegation is { Length: > 0 } d ? $" · {d}" : ""),
        _ => (proposal is not null ? "Next up" : item.RepoBusy ? "Repo busy" : item.Old ? "Old: groom it?" : "") +
             (item.Reserved > 0 ? $" · {Formatting.Tokens(item.Reserved)} reserved" : "") +
             (item.Estimate is { } e ? $" · ~{Formatting.Tokens(e.Fresh)}" : "") +
             // Assigned to a user (M.ORCH-T668): dispatched only on their login.
             (item.Assignee is { } who ? $" · for {who}" : ""),
    };

    /// <summary>The queue row for <paramref name="item"/> at <paramref name="rank"/>.</summary>
    public static QueueRowEntry Row(QueueItem item, int rank, Proposal? proposal, string? delegation, string? movingText, DateTime nowUtc) =>
        new(item.Id, item.Repo, rank, item.IsAssigned, proposal is not null, proposal?.Reason ?? "", QueueStatus(item, movingText, proposal, delegation, nowUtc));
}
