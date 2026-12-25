using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Mesh;
using MindAttic.Tickets.Data;
using MindAttic.Tickets.Log;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// The hub's <c>store.tickets.*</c> operations (M.ORCH-T5598, docs/contracts/HUB_STORE.md "Tickets"), run by the Tickets library over the
/// hub's own ticket store. Each takes the params it names and refuses any other, so a spoke can't pass the CLI's <c>--root</c> or
/// another option; a value is only ever data, never a command line. An answer stays under the hub's request cap: the
/// lists come in pages, and a long history loses its oldest events and says so. A kept node is answered as though only its own
/// organization's repos existed (<see cref="GatewayHubTicketScope"/>, M.ORCH-T5661).
/// </summary>
internal static class GatewayHubTickets
{
    public const string List = "store.tickets.list", Show = "store.tickets.show", Queue = "store.tickets.queue", New = "store.tickets.new",
        Note = "store.tickets.note", Link = "store.tickets.link", Level = "store.tickets.level", Priority = "store.tickets.priority",
        Label = "store.tickets.label", Describe = "store.tickets.describe", Changes = "store.tickets.changes";

    /// <summary>What an answer keeps free of rows for its envelope.</summary>
    private const int EnvelopeBytes = 1024;

    private const int IdMax = 64, NameMax = 256;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The operations, over the ticket database <paramref name="open"/> opens for each call (null while there is none).
    /// <paramref name="repos"/> gives the repos a caller's machine may see and change, null for all of them.</summary>
    public static IReadOnlyDictionary<string, HubStoreOp> Ops(Func<TicketsDb?> open, MeshHubOptions options, Func<string, Func<string, bool>?> repos)
    {
        var maxBytes = options.MaxRequestKb * 1024 - EnvelopeBytes;

        HubStoreOp Op(bool write, string[] takes, Func<TicketsDb, GatewayHubTicketScope, JsonObject, (JsonNode? Result, int Rows)> run, bool durable = false) =>
            new(write, (machine, args) =>
            {
                foreach (var (name, _) in args)
                    if (!takes.Contains(name) && !(write && name is ("requestId" or "machine"))) throw GatewayHubStore.Refused("a param this operation doesn't take");
                var mine = repos(machine);
                using var db = open() ?? throw new MeshStoreException(MeshStoreException.Unavailable, "the hub has no ticket database");
                var scope = new GatewayHubTicketScope(db, machine, mine);
                // The library says what is wrong with an argument by these; left alone they would read as its server failing.
                try { return Task.FromResult(run(db, scope, args)); }
                catch (Exception e) when (e is KeyNotFoundException or ArgumentException or FormatException || (e is InvalidOperationException && write))
                {
                    throw GatewayHubStore.Refused(scope.Line(e.Message) ? e.Message : "the ticket store refuses that");
                }
            }) { Durable = durable };

        // A write that changes one ticket, answered with that ticket.
        HubStoreOp Change(string[] takes, Action<TicketsDb, GatewayHubTicketScope, string, JsonObject> change, bool durable = false) =>
            Op(true, ["id", .. takes], (db, scope, args) =>
            {
                var id = Existing(db, scope, args, "id");
                change(db, scope, id, args);
                return (Fit(Row(db, scope, id), maxBytes), 1);
            }, durable);

        return new Dictionary<string, HubStoreOp>
        {
            [List] = Op(false, ["repo", "status", "type", "since", "label", "query", "skip", "limit"], (db, scope, args) =>
            {
                var (status, type, since) = (Text(args, "status", IdMax), Text(args, "type", IdMax), Text(args, "since", IdMax));
                var label = Text(args, "label", NameMax) is { } l ? TicketsDb.NormalizeLabel(l) ?? throw GatewayHubStore.Refused("label isn't a label") : null;
                var query = Text(args, "query", 4096) is { } q ? TicketQuery.Parse(q) : null;
                var labels = db.AllLabels();
                var names = db.Names();
                var states = query is null ? null : db.QueueStates();
                var graph = scope.Graph();
                IReadOnlyList<string> LabelsOf(string id) => labels.TryGetValue(id, out var of) ? of : [];
                var rows = db.Tickets(Text(args, "repo", NameMax))
                    .Where(x => scope.Repo(x.Repo))
                    .Where(x => status is null || x.Ticket.Status == status)
                    .Where(x => type is null || x.Ticket.Type == type)
                    .Where(x => since is null || string.CompareOrdinal(x.Ticket.Date, since) >= 0)
                    .Where(x => label is null || LabelsOf(x.Ticket.Id).Contains(label))
                    .Where(x => query is null || query.Matches(new TicketFacts(x.Repo, x.Ticket,
                        states!.TryGetValue(x.Ticket.Id, out var s) ? s.Approval : TicketsDb.Proposed, LabelsOf(x.Ticket.Id))));
                return Page(rows.Select(x => Node(new
                {
                    repo = x.Repo, id = x.Ticket.Id, name = names.GetValueOrDefault(x.Ticket.Id), date = x.Ticket.Date, type = x.Ticket.Type,
                    status = x.Ticket.Status, summary = x.Ticket.Summary, @ref = x.Ticket.Ref, labels = LabelsOf(x.Ticket.Id),
                    level = TicketsDb.LevelOf(LabelsOf(x.Ticket.Id)), parent = graph.Parents(x.Ticket.Id).FirstOrDefault()?.Id,
                    epic = TicketsDb.EpicAncestor(graph, labels, x.Ticket.Id),
                })), args, options.MaxBatchRows, maxBytes);
            }),
            [Queue] = Op(false, ["repo", "agent", "skip", "limit"], (db, scope, args) =>
            {
                var work = db.WorkStates();
                return Page(scope.Queue(Text(args, "repo", NameMax), Text(args, "agent", NameMax)).Select(x =>
                {
                    var w = work.GetValueOrDefault(x.Ticket.Id) ?? TicketWork.None;
                    return Node(new
                    {
                        repo = x.Repo, id = x.Ticket.Id, name = x.Name, caption = x.Caption, date = x.Ticket.Date,
                        weight = x.Weight?.Value ?? 0, why = x.Weight?.Why ?? "", type = x.Ticket.Type,
                        approval = x.Approval, priority = x.Priority, estimate = x.Estimate, summary = x.Ticket.Summary, @ref = x.Ticket.Ref,
                        assignee = w.Assignee, reserved = w.Reserved, requires = db.Requires(x.Ticket.Id).Where(scope.Item), scope = x.Scope,
                        working = w.IsWorking ? new { login = w.Login, session = w.Session, since = w.Since, role = w.Role, subagent = w.Subagent, model = w.Model, identity = w.Identity } : null,
                    });
                }), args, options.MaxBatchRows, maxBytes);
            }),
            [Show] = Op(false, ["id"], (db, scope, args) =>
            {
                var id = Existing(db, scope, args, "id");
                var row = Row(db, scope, id);
                row["notes"] = Node(db.Notes(id).Select(n => new { seq = n.Seq, author = n.Author, at = n.At, markdown = n.Markdown }));
                row["history"] = Node(History(scope.History(db.History(id))));
                return (Fit(row, maxBytes), 1);
            }),
            [New] = Op(true, ["repo", "type", "summary", "ref", "name", "description", "parent", "level", "approved", "labels"], (db, scope, args) =>
            {
                // Everything is checked before the ticket is added: one refused half way would be filed again by its retry.
                var (repo, type, summary) = (Needed(args, "repo", NameMax), Needed(args, "type", IdMax), Needed(args, "summary"));
                if (!TicketRules.Types.Contains(type)) throw GatewayHubStore.Refused($"type must be one of {string.Join(", ", TicketRules.Types)}");
                scope.CheckNew(repo, summary);
                var level = Text(args, "level", IdMax) is { } l ? LevelNamed(l) : null;
                var labels = Labels(args, "labels");
                var parent = args["parent"] is null ? null : Existing(db, scope, args, "parent");
                var approved = Flag(args, "approved");
                var id = db.Add(repo, type, TicketRules.Open, summary, Text(args, "ref") ?? "", description: Text(args, "description"), name: Text(args, "name", NameMax)).Id;
                if (level is not null) db.SetLevel(id, level);
                if (labels.Count > 0) db.AddLabels(id, labels);
                if (parent is not null)
                {
                    db.AddLink(id, parent, "part-of", null);
                    db.SetPriority(id, db.QueueState(parent).Priority);
                }
                else if (level != TicketsDb.LevelEpic) db.SeatInIntake(repo, id);
                if (approved) db.Approve(id);
                return (Fit(Row(db, scope, id), maxBytes), 1);
            }, durable: true),
            // Notes only ever append, so a retry after a restart mustn't add a second.
            [Note] = Change(["markdown", "author"], (db, scope, id, args) =>
                db.AddNote(id, Text(args, "author", NameMax) ?? scope.Machine, Needed(args, "markdown")), durable: true),
            [Link] = Change(["kind", "to", "note", "remove"], (db, scope, id, args) =>
            {
                var (kind, to) = (Needed(args, "kind", IdMax), Needed(args, "to", IdMax).Trim());
                if (!scope.Item(to)) throw NoTicket("to");
                if (Flag(args, "remove")) db.RemoveLink(id, to, kind);
                else db.AddLink(id, to, kind, Text(args, "note"));
            }),
            [Level] = Change(["level"], (db, _, id, args) => db.SetLevel(id, LevelNamed(Needed(args, "level", IdMax)))),
            [Priority] = Change(["priority", "cascade"], (_, scope, id, args) =>
                scope.SetPriority(id, Number(args, "priority", long.MinValue) ?? throw GatewayHubStore.Refused("no priority given"), Flag(args, "cascade"))),
            [Label] = Change(["add", "remove"], (db, _, id, args) =>
            {
                var (add, remove) = (Labels(args, "add"), Labels(args, "remove"));
                if (add.Count + remove.Count == 0) throw GatewayHubStore.Refused("no labels given");
                if (remove.Count > 0) db.RemoveLabels(id, remove);
                if (add.Count > 0) db.AddLabels(id, add);
            }),
            [Describe] = Change(["text", "clear"], (db, _, id, args) =>
            {
                var clear = Flag(args, "clear");
                if (clear == (args["text"] is not null)) throw GatewayHubStore.Refused("give text or clear, one of them");
                db.SetDescription(id, clear ? null : Needed(args, "text"));
            }),
            [Changes] = Op(false, ["since", "mark", "after", "limit"], (db, scope, args) =>
            {
                var since = Number(args, "since", 0) ?? throw GatewayHubStore.Refused("no since given");
                var after = Text(args, "after", IdMax);
                var changed = db.ChangedTicketsSince(since);
                // Later pages keep the first one's mark, so a ticket that changes between two pages comes again after it.
                var mark = Number(args, "mark", 0) ?? changed.After;
                var left = changed.Tickets.OrderBy(t => t.Ticket.Id, StringComparer.OrdinalIgnoreCase)
                    .Where(t => scope.Repo(t.Repo)).Where(t => after is null || StringComparer.OrdinalIgnoreCase.Compare(t.Ticket.Id, after) > 0).ToList();
                var rows = Take(left.Select(t => Fit(Node(new
                {
                    repo = t.Repo, id = t.Ticket.Id, name = t.Name, date = t.Ticket.Date, type = t.Ticket.Type, status = t.Ticket.Status,
                    summary = t.Ticket.Summary, @ref = t.Ticket.Ref, approval = t.Approval, priority = t.Priority, estimate = t.Estimate,
                    labels = t.Labels, working = t.Working, history = History(scope.History(t.History)),
                }), maxBytes)), Limit(args, options.MaxBatchRows), maxBytes);
                return (new JsonObject
                {
                    ["version"] = mark, ["next"] = rows.Count < left.Count ? left[rows.Count - 1].Ticket.Id : null, ["tickets"] = rows,
                }, rows.Count);
            }),
        };
    }

    /// <summary>A ticket as it is now, with its description and links.</summary>
    private static JsonObject Row(TicketsDb db, GatewayHubTicketScope scope, string id)
    {
        var (repo, t) = db.Ticket(id)!.Value;
        var (approval, priority) = db.QueueState(t.Id);
        var (labels, work) = (db.Labels(t.Id), db.Work(t.Id));
        return Node(new
        {
            repo, id = t.Id, name = db.Name(t.Id), date = t.Date, type = t.Type, status = t.Status, summary = t.Summary, @ref = t.Ref,
            description = db.Description(t.Id), approval, priority, labels, level = TicketsDb.LevelOf(labels), requires = db.Requires(t.Id).Where(scope.Item),
            links = scope.Links(db.Links(t.Id)).Select(l => new { from = l.From, kind = l.Kind, to = l.To, note = l.Note }),
            assignee = work.Assignee, reserved = work.Reserved,
            working = work.IsWorking ? new { login = work.Login, session = work.Session, since = work.Since } : null,
        }).AsObject();
    }

    private static IEnumerable<object> History(IEnumerable<TicketEvent> events) => events.Select(e => new { at = e.At, field = e.Field, old = e.Old, @new = e.New });

    /// <summary>One page of <paramref name="rows"/> from <c>skip</c>, and the <c>skip</c> of the next (null on the last).</summary>
    private static (JsonNode? Result, int Rows) Page(IEnumerable<JsonNode> rows, JsonObject args, int maxRows, int maxBytes)
    {
        var skip = (int)(Number(args, "skip", 0, int.MaxValue / 2) ?? 0);
        var limit = Limit(args, maxRows);
        // One row past the page is read, only to know whether there is a next one.
        var read = rows.Skip(skip).Take(limit + 1).ToList();
        var page = Take(read, limit, maxBytes);
        return (new JsonObject { ["next"] = page.Count < read.Count ? skip + page.Count : null, ["tickets"] = page }, page.Count);
    }

    /// <summary>The first of <paramref name="rows"/> that fit, always one when there is any.</summary>
    private static JsonArray Take(IEnumerable<JsonNode> rows, int limit, int maxBytes)
    {
        var (page, bytes) = (new JsonArray(), 0);
        foreach (var row in rows.Take(limit))
        {
            var size = Size(row) + 1;
            if (size > maxBytes) throw TooBig();
            if (bytes + size > maxBytes) break;
            bytes += size;
            page.Add(row);
        }
        return page;
    }

    /// <summary><paramref name="ticket"/>, its oldest history and then its oldest notes dropped until it fits, with <c>truncated</c> set.</summary>
    private static JsonNode Fit(JsonNode ticket, int maxBytes)
    {
        var over = Size(ticket) + 32 - maxBytes;
        if (over <= 0) return ticket;
        foreach (var list in new[] { ticket["history"] as JsonArray, ticket["notes"] as JsonArray })
            while (over > 0 && list is { Count: > 0 })
            {
                over -= Size(list[0]!) + 1;
                list.RemoveAt(0);
            }
        if (over > 0) throw TooBig();
        ticket["truncated"] = true;
        return ticket;
    }

    private static int Size(JsonNode node) => JsonSerializer.SerializeToUtf8Bytes(node).Length;

    private static MeshStoreException TooBig() => new(MeshStoreException.TooLarge, "a ticket's own row passes the hub's MeshHubMaxRequestKb");

    private static JsonNode Node(object value) => JsonSerializer.SerializeToNode(value, Json)!;

    /// <summary>The current id of the ticket <paramref name="name"/> names, which may be one it used to have. One the caller
    /// may not see is refused as one that doesn't exist.</summary>
    private static string Existing(TicketsDb db, GatewayHubTicketScope scope, JsonObject args, string name) =>
        db.Ticket(Needed(args, name, IdMax).Trim()) is { } found && scope.Repo(found.Repo) ? found.Ticket.Id : throw NoTicket(name);

    private static MeshStoreException NoTicket(string name) => GatewayHubStore.Refused($"{name}: no such ticket");

    private static string LevelNamed(string level) =>
        TicketsDb.NormalizeLevel(level) ?? throw GatewayHubStore.Refused($"level must be one of {string.Join(", ", TicketsDb.Levels)}");

    private static List<string> Labels(JsonObject args, string name)
    {
        if (args[name] is not { } given) return [];
        if (given is not JsonArray list) throw GatewayHubStore.Refused($"{name} isn't a list");
        return [.. list.Select(l => l is JsonValue v && v.TryGetValue<string>(out var text) && TicketsDb.NormalizeLabel(text) is { } label
            ? label : throw GatewayHubStore.Refused($"{name} has something that isn't a label"))];
    }

    // The whole call is already capped by MeshHubMaxRequestKb, so a long text needs no cap of its own.
    private static string? Text(JsonObject args, string name, int max = int.MaxValue) => GatewayHubStore.Text(args, name, max);

    private static string Needed(JsonObject args, string name, int max = int.MaxValue) =>
        Text(args, name, max) is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw GatewayHubStore.Refused($"no {name} given");

    private static bool Flag(JsonObject args, string name) =>
        args[name] is { } given && (given is JsonValue v && v.TryGetValue<bool>(out var yes) ? yes : throw GatewayHubStore.Refused($"{name} isn't true or false"));

    private static int Limit(JsonObject args, int most) => (int)Math.Min(Number(args, "limit", 1) ?? most, most);

    private static long? Number(JsonObject args, string name, long min, long max = long.MaxValue)
    {
        if (args[name] is not { } given) return null;
        // One read off the wire is a JsonElement and one made in this process its own type; both read as a long through their text.
        return given is JsonValue && given.GetValueKind() == JsonValueKind.Number && long.TryParse(given.ToJsonString(), out var n) && n >= min && n <= max
            ? n : throw GatewayHubStore.Refused($"{name} isn't a number in range");
    }
}
