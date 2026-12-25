using System.Diagnostics;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.SideBar.Gateway;

internal static partial class GatewayHubTickets
{
    /// <summary>
    /// One page of the change feed (M.ORCH-T5662), in repo and then ID order. On SQL Server the version is change tracking's, so a
    /// note alone counts; a SQLite store has only its events, which a note isn't one of. A sync from 0, or from a version tracking no
    /// longer goes back to, is every ticket. Repos are read one at a time from where the last page ended, and each ticket's history and
    /// notes only as it goes on the page. A page ends early at half of <c>MeshHubCallTimeoutSeconds</c>, so it can be empty and not the last.
    /// </summary>
    private static (JsonNode? Result, int Rows) ChangesPage(TicketsDb db, JsonObject args, MeshHubOptions options, int maxBytes, GatewayHubTicketScope scope)
    {
        var clock = Stopwatch.StartNew();
        bool Late() => clock.Elapsed.TotalSeconds * 2 >= options.CallTimeoutSeconds;

        var since = Number(args, "since", 0) ?? throw GatewayHubStore.Refused("no since given");
        var (fromRepo, fromId) = Cursor(Text(args, "after", NameMax + IdMax + 1));
        var limit = Limit(args, options.MaxBatchRows);
        // The version is read before the tickets: a change made meanwhile comes again after it, never not at all.
        var (version, changed) = ChangedIds(db, since);
        // Later pages keep the first one's mark, so a ticket that changes between two pages comes again after it.
        version = Number(args, "mark", 0) ?? version;

        // A few changed tickets are read by ID; many, or all, a repo at a time. Both go in the same order, as a sync can turn from one to the other.
        var few = changed is not null && changed.Count <= options.MaxBatchRows
            ? db.TicketsById(changed).Values.ToLookup(t => t.Repo, t => t.Ticket, StringComparer.OrdinalIgnoreCase) : null;
        var repos = (few is null ? db.Repos().Select(r => r.Name) : few.Select(g => g.Key))
            .Where(r => scope.Repo(r) && StringComparer.OrdinalIgnoreCase.Compare(r, fromRepo) >= 0).Order(StringComparer.OrdinalIgnoreCase);

        var state = new Lazy<FeedState>(() => new(db.QueueStates(), db.Estimates(), db.AllLabels(), db.Names(), db.WorkStates()));
        var (page, bytes, reposRead) = (new JsonArray(), 0, 0);
        (JsonNode?, int) Answer(string? next) => (new JsonObject { ["version"] = version, ["next"] = next, ["tickets"] = page }, page.Count);

        foreach (var repo in repos)
        {
            var next = $"{repo}/{(repo.Equals(fromRepo, StringComparison.OrdinalIgnoreCase) ? fromId : "")}";
            if (reposRead++ > 0 && Late()) return Answer(next);
            var after = Cursor(next).Id;
            var tickets = few is not null ? few[repo] : db.Tickets(repo).Select(t => t.Ticket).Where(t => changed?.Contains(t.Id) ?? true);
            foreach (var t in tickets.Where(t => StringComparer.OrdinalIgnoreCase.Compare(t.Id, after) > 0).OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase))
            {
                if (page.Count == limit || (page.Count > 0 && Late())) return Answer(next);
                var row = FeedRow(db, scope, repo, t, state.Value, maxBytes);
                var size = Size(row) + 1;
                if (page.Count > 0 && bytes + size > maxBytes) return Answer(next);
                bytes += size;
                page.Add(row);
                next = $"{repo}/{t.Id}";
            }
        }
        return Answer(null);
    }

    private sealed record FeedState(IReadOnlyDictionary<string, (string Approval, long Priority)> Queue, IReadOnlyDictionary<string, long> Estimates,
        IReadOnlyDictionary<string, IReadOnlyList<string>> Labels, IReadOnlyDictionary<string, string> Names, IReadOnlyDictionary<string, TicketWork> Work);

    private static JsonNode FeedRow(TicketsDb db, GatewayHubTicketScope scope, string repo, Ticket t, FeedState state, int maxBytes)
    {
        var (approval, priority) = state.Queue.TryGetValue(t.Id, out var q) ? q : (TicketsDb.Proposed, 0L);
        return Fit(Node(new
        {
            repo, id = t.Id, name = state.Names.GetValueOrDefault(t.Id), date = t.Date, type = t.Type, status = t.Status,
            summary = t.Summary, @ref = t.Ref, approval, priority, estimate = state.Estimates.TryGetValue(t.Id, out var e) ? e : (long?)null,
            labels = state.Labels.GetValueOrDefault(t.Id) ?? [], working = state.Work.GetValueOrDefault(t.Id)?.IsWorking ?? false,
            notes = Notes(db, t.Id), history = History(scope.History(db.History(t.Id))),
        }), maxBytes);
    }

    /// <summary>The store's version now, and the IDs of the tickets changed after <paramref name="since"/>, null for every ticket.</summary>
    private static (long Version, HashSet<string>? Ids) ChangedIds(TicketsDb db, long since)
    {
        if (db.OnServer)
        {
            if (since == 0) return (db.CurrentVersion(), null);
            var changes = db.ChangedSince(since);
            return (changes.Version, changes.FullReload ? null : new(changes.Changed.Keys, StringComparer.OrdinalIgnoreCase));
        }
        var version = db.LatestEventSeq();
        return (version, since == 0 ? null : new(db.Activity(since, int.MaxValue).Select(e => e.TicketId), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A page's <c>next</c>, <c>repo/id</c>, taken apart; the ID is empty at a repo's start.</summary>
    private static (string Repo, string Id) Cursor(string? after)
    {
        if (after is null) return ("", "");
        var at = after.LastIndexOf('/');
        return at > 0 ? (after[..at], after[(at + 1)..]) : throw GatewayHubStore.Refused("after isn't a page's next");
    }
}
