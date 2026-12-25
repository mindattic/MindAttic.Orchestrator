using System.Text.Json;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Tickets;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.SideBar.Scheduling;

/// <summary>
/// Cross reviews on tickets (M.ORCH-T5636): <see cref="Record"/> notes a <see cref="CrossReview"/> on its ticket and files each
/// finding under it as a fix that waits for the owner's approval, and <see cref="Tick"/> is the daemon's, which reviews each ticket
/// as it closes while <see cref="OrchestratorSettings.CrossReviewOnClose"/> is on. One review runs at a time.
/// </summary>
public sealed class CrossReviews(JsonStore store)
{
    /// <summary>The author of the note a review leaves, which also says the ticket had one.</summary>
    public const string NoteAuthor = "orchestrator (cross review)";

    /// <summary>The label on each fix a review files. A ticket carrying it isn't reviewed when it closes, so a review never leads to another.</summary>
    public const string Label = "cross-review";

    /// <summary>The state row of what the daemon has read and still has to review.</summary>
    internal const string StateName = "cross-review";

    /// <summary>How often closed tickets are looked for: each look reads the whole changed rows.</summary>
    internal static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(5);

    /// <summary>How long a review that failed, or whose vendor has no room, waits before it's tried again.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    /// <summary>How many times a review may fail before its ticket is left without one.</summary>
    internal const int MaxTries = 3;

    /// <summary>A closed ticket waiting for its review.</summary>
    internal sealed record Waiting(string Ticket, string Repo, int Tries = 0, DateTime? NotBeforeUtc = null);

    /// <summary>The ticket event read up to, and the tickets waiting. Kept, so a daemon restart loses none.</summary>
    internal sealed record State(long After, IReadOnlyList<Waiting> Queue);

    /// <summary>Where a review goes: its own long-running task; the gate runner's counts it against its lease.</summary>
    internal Func<Func<CrossReview.Result>, Task<CrossReview.Result>> Spawn { get; init; } =
        work => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private (Waiting Of, Task<CrossReview.Result> Task)? running;
    private DateTime checkedUtc = DateTime.MinValue;

    /// <summary>The ticket whose review runs now; null when none does.</summary>
    public string? Running => running?.Of.Ticket;

    /// <summary>
    /// Notes <paramref name="review"/> on <paramref name="ticketId"/> and files each finding under it as a proposed fix, unless an
    /// open one under it already says the same. Returns the tickets filed.
    /// </summary>
    public static IReadOnlyList<string> Record(TicketsDb db, string repo, string ticketId, CrossReview.Result review)
    {
        var open = db.Graph().Children(ticketId).Where(c => c.IsTicket && c.IsOpen).Select(c => c.Summary).ToHashSet(StringComparer.Ordinal);
        var filed = new List<string>();
        foreach (var finding in review.Findings)
        {
            var summary = finding.ToString().Replace('|', '/');
            if (summary.Length > 500) summary = summary[..497] + "...";
            if (!open.Add(summary)) continue;
            var t = db.Add(repo, "fix", TicketRules.Open, summary, "");
            db.AddLink(t.Id, ticketId, TicketsDb.PartOf);
            db.SetLevel(t.Id, "task");
            db.AddLabels(t.Id, [OpenTicketSource.AutoFiledLabel, Label]);
            filed.Add(t.Id);
        }
        db.AddNote(ticketId, NoteAuthor, Said(review) + (filed.Count > 0 ? $"\n\nFiled as proposed fixes under it: {string.Join(", ", filed)}." : ""));
        return filed;
    }

    /// <summary>A review in words: who read which commits, then each finding on its own line.</summary>
    public static string Said(CrossReview.Result review) =>
        $"{review.By} reviewed {string.Join(", ", review.Commits.Select(c => c.Length > 9 ? c[..9] : c))}: " +
        (review.Findings.Count == 0 ? "nothing wrong found." : $"{review.Findings.Count} finding{(review.Findings.Count == 1 ? "" : "s")}.\n" +
            string.Concat(review.Findings.Select(f => $"\n- {f}")));

    /// <summary>
    /// Records the review that finished; then, with <paramref name="settings"/>'s CrossReviewOnClose on and
    /// <paramref name="mayStart"/> (the lease holder), queues the tickets closed since the last look and starts the next one's
    /// review, if its vendor has room. Turned off, it forgets the queue: turned on again, it starts from the tickets closed after that.
    /// </summary>
    public IReadOnlyList<MainlineTests.Line> Tick(IEnumerable<(string Name, string Path)> repos, Func<TicketsDb?> openTickets, Snapshot snapshot,
        OrchestratorSettings settings, DateTime nowUtc, bool mayStart)
    {
        var lines = new List<MainlineTests.Line>();
        if (running is { Task.IsCompleted: true } done)
        {
            running = null;
            Finish(done.Of, done.Task, openTickets, nowUtc, lines);
        }
        if (!mayStart) return lines;
        var state = Load();
        if (!settings.CrossReviewOnClose)
        {
            if (state is not null) store.Db.SaveState(StateName, "null");
            return lines;
        }
        if (nowUtc - checkedUtc >= CheckEvery)
        {
            checkedUtc = nowUtc;
            using var db = openTickets();
            if (db is null) return lines;
            var next = state is null ? new State(db.LatestEventSeq(), []) : WithClosed(db, state);
            if (next != state) Save(state = next);
        }
        if (running is not null || state is null) return lines;

        var paths = repos.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Path, StringComparer.OrdinalIgnoreCase);
        if (state.Queue.FirstOrDefault(w => !(w.NotBeforeUtc > nowUtc)) is not { } due) return lines;
        var commits = paths.TryGetValue(due.Repo, out var path) ? CrossReview.CommitsOf(path, due.Ticket) : [];
        if (commits.Count == 0)
        {
            // Closed without a commit here (a container, research, or a repo this machine hasn't got): nothing to review.
            Requeue(due, null);
            return lines;
        }
        var by = CrossReview.Reviewer(CrossReview.AuthorOf(CrossReview.MessagesOf(path!, commits)));
        var room = by == Providers.Claude ? DiffReview.PickLogin(nowUtc, settings).Account is not null
            : ProviderChoice.HasRoom(by, snapshot, settings.ProviderCapPercent);
        if (!room)
        {
            Requeue(due, due with { NotBeforeUtc = nowUtc + RetryAfter });
            return lines;
        }
        running = (due, Spawn(() => CrossReview.ReviewAsync(path!, commits, by, null, settings).GetAwaiter().GetResult()));
        lines.Add(new(false, $"cross review: {by} is reviewing {due.Ticket}"));
        return lines;
    }

    /// <summary><paramref name="state"/> read up to now, with each ticket that closed since and hasn't had its review in the queue.</summary>
    private static State WithClosed(TicketsDb db, State state)
    {
        var changed = db.ChangedTicketsSince(state.After);
        if (changed.After == state.After) return state;
        var closed = changed.Tickets.Where(t => t.Ticket.Status == TicketRules.Closed
            && !t.Labels.Contains(Label, StringComparer.OrdinalIgnoreCase)
            && !state.Queue.Any(w => w.Ticket.Equals(t.Ticket.Id, StringComparison.OrdinalIgnoreCase))
            && !Reviewed(db, t.Ticket.Id));
        return new(changed.After, [.. state.Queue, .. closed.Select(t => new Waiting(t.Ticket.Id, t.Repo))]);
    }

    private static bool Reviewed(TicketsDb db, string ticketId) => db.Notes(ticketId).Any(n => n.Author == NoteAuthor);

    private void Finish(Waiting of, Task<CrossReview.Result> task, Func<TicketsDb?> openTickets, DateTime nowUtc, List<MainlineTests.Line> lines)
    {
        string? error;
        if (!task.IsCompletedSuccessfully) error = task.Exception?.GetBaseException().Message ?? "it was cancelled";
        else if (task.Result is { Ok: false } failed) error = failed.Error;
        else
        {
            try
            {
                using var db = openTickets();
                if (db is null) error = "the ticket database couldn't be opened";
                else
                {
                    // Another machine's daemon shares this ticket database and may have reviewed it meanwhile.
                    var filed = Reviewed(db, of.Ticket) ? [] : Record(db, of.Repo, of.Ticket, task.Result);
                    lines.Add(new(false, $"cross review: {task.Result.By} found {task.Result.Findings.Count} in {of.Ticket}" +
                        (filed.Count > 0 ? $"; filed {string.Join(", ", filed)} under it" : "")));
                    error = null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Data.Common.DbException)
            {
                error = ex.Message;
            }
        }
        var tries = of.Tries + 1;
        Requeue(of, error is null || tries >= MaxTries ? null : of with { Tries = tries, NotBeforeUtc = nowUtc + RetryAfter });
        if (error is not null)
            lines.Add(new(true, $"cross review: {of.Ticket}'s failed{(tries >= MaxTries ? $" {tries} times; left without one" : "; trying again later")}: {error}"));
    }

    /// <summary>Takes <paramref name="was"/> out of the queue, or puts <paramref name="now"/> at its end in its place.</summary>
    private void Requeue(Waiting was, Waiting? now)
    {
        if (Load() is not { } state) return; // turned off meanwhile
        Save(state with { Queue = [.. state.Queue.Where(w => w.Ticket != was.Ticket), .. now is null ? Array.Empty<Waiting>() : [now]] });
    }

    private State? Load()
    {
        try { return store.Db.LoadState(StateName) is { } row ? JsonSerializer.Deserialize<State>(row.Value, Json) : null; }
        catch (JsonException) { return null; }
    }

    private void Save(State state) => store.Db.SaveState(StateName, JsonSerializer.Serialize(state, Json));
}
