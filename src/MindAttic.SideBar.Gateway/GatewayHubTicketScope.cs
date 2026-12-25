using System.Data.Common;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets.Data;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// What one <c>store.tickets.*</c> caller may see and change (M.ORCH-T5661, docs/contracts/HUB_STORE.md "Tickets"): everything for one of
/// the owner's own machines (<paramref name="repos"/> null), and for a kept node only the repos <paramref name="repos"/> says yes to.
/// Every id an answer carries is asked of <see cref="Item"/>, and one that isn't the caller's is left out or refused exactly as one that
/// doesn't exist. Made for one call: it keeps what it read.
/// </summary>
internal sealed partial class GatewayHubTicketScope(TicketsDb db, string machine, Func<string, bool>? repos)
{
    private Dictionary<string, bool>? items;

    /// <summary>The caller's roster machine.</summary>
    public string Machine => machine;

    /// <summary>Whether the caller sees every repo.</summary>
    public bool All => repos is null;

    public bool Repo(string repo) => repos is null || repos(repo);

    /// <summary>Whether <paramref name="id"/> is a ticket (by its current or a former id) or a story of the caller's repos. A milestone
    /// spans repos, so for a kept node it never is.</summary>
    public bool Item(string id)
    {
        if (repos is null) return true;
        items ??= db.Tickets().ToDictionary(t => t.Ticket.Id, t => repos(t.Repo), StringComparer.OrdinalIgnoreCase);
        if (items.TryGetValue(id, out var known)) return known;
        return items[id] = db.Ticket(id) is { } ticket ? repos(ticket.Repo) : db.Story(id) is { Count: > 0 } stories && stories.All(s => repos(s.Repo));
    }

    /// <summary>Whether a line the ticket database wrote names no ticket, story, epic or milestone but the caller's.</summary>
    public bool Line(string? text) => repos is null || text is null || ItemIds().Matches(text).All(m => Item(m.Value));

    public IEnumerable<Link> Links(IEnumerable<Link> links) => links.Where(l => Item(l.From) && Item(l.To));

    public IEnumerable<TicketEvent> History(IEnumerable<TicketEvent> events) => events.Where(e => Line(e.Old) && Line(e.New));

    /// <summary>The graph of the caller's tickets, as though there were no others.</summary>
    public TicketGraph Graph() => repos is null ? db.Graph() : TicketGraph.Build(db.Tickets().Where(t => repos(t.Repo)), Links(db.AllLinks()), db.Names());

    /// <summary>The queue, for a kept node weighed and ordered by its own tickets alone, as <see cref="TicketsDb.Queue"/> orders it.</summary>
    public IEnumerable<QueueEntry> Queue(string? repo, string? agent)
    {
        var rows = db.Queue(repo, agent);
        if (repos is null) return rows;
        var weights = GraphWeight.Of(Graph());
        return GraphWeight.Order(rows.Where(q => repos(q.Repo))
            .Select(q => q with { Weight = weights.GetValueOrDefault(q.Ticket.Id) ?? GraphWeight.None(q.Ticket.Id) })
            .OrderBy(q => q.Estimate ?? long.MaxValue).ThenBy(q => q.Ticket.Date, StringComparer.Ordinal).ThenBy(q => q.Repo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(q => q.Ticket.Id.Length).ThenBy(q => q.Ticket.Id, StringComparer.OrdinalIgnoreCase), q => q.Priority, q => q.Weight!.Value);
    }

    /// <summary>Refuses a new ticket in a repo that isn't the caller's, or whose summary's "blocked by", which the library makes a link of,
    /// names a ticket that isn't.</summary>
    public void CheckNew(string repo, string summary)
    {
        if (repos is null) return;
        if (!db.Repos().Any(r => r.Name.Equals(repo, StringComparison.OrdinalIgnoreCase) && repos(r.Name))) throw GatewayHubStore.Refused("repo: no such repo");
        if (!BlockedBy().Matches(summary).All(m => Item(m.Groups["id"].Value))) throw GatewayHubStore.Refused("summary: blocked by no such ticket");
    }

    /// <summary>Sets a priority, its cascade reaching only the caller's tickets.</summary>
    public void SetPriority(string id, long priority, bool cascade)
    {
        if (repos is null || !cascade) { db.SetPriority(id, priority, cascade); return; }
        foreach (var t in Graph().Descendants(id).Where(n => n.IsOpen).Select(n => n.Id).Prepend(id).ToList()) db.SetPriority(t, priority);
    }

    /// <summary>The repos each caller's machine may see, null for all of them. A roster member with a <see cref="RosterMember.Keeper"/> is
    /// a kept node, and gets the repos of its keeper's org by the rule dispatch uses (<see cref="OrgRouting"/>). When the roster, the
    /// orgs or the settings can't be read the call is refused, never let through unfiltered.</summary>
    public static Func<string, Func<string, bool>?> ByRoster(Func<RosterBody?>? roster, Func<OrgDirectory>? orgs, Func<OrchestratorSettings?>? settings) => machine =>
    {
        if (Keepers(roster?.Invoke(), machine) is not { } keepers) throw Unknown();
        if (keepers.Count == 0) return null;
        // A blank keeper would read as the hub's own global login.
        if (keepers.Count > 1 || keepers[0].Length == 0) throw GatewayHubStore.Refused("the roster doesn't name this node's one keeper");
        if (settings?.Invoke() is not { } set || orgs is null) throw Unknown();
        OrgRouting routing;
        try { routing = new(orgs(), set.RepoOrgs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or DbException) { throw Unknown(); }
        var org = routing.OrgOfLogin(keepers[0]);
        return repo => routing.OrgOfRepo(repo) == org;
    };

    /// <summary>The logins of the members who keep <paramref name="machine"/>: none for one of the owner's own, null when the roster can't
    /// be read or doesn't name it, which is never to be taken for the owner's own.</summary>
    public static IReadOnlyList<string>? Keepers(RosterBody? roster, string machine)
    {
        var now = DateTimeOffset.UtcNow;
        var members = roster?.Members.Where(m => string.Equals(m.Machine, machine, StringComparison.OrdinalIgnoreCase) && !roster.Refuses(m.NodeId, now)).ToList();
        return members is not { Count: > 0 } ? null
            : [.. members.Where(m => m.Keeper is not null).Select(m => OrgMember.NormalizeLogin(Providers.Claude, m.Keeper)).Distinct()];
    }

    /// <summary>The kept node <paramref name="machine"/> is, whose <see cref="KeptNode.Repo"/> says which repos are its keeper's org's, a
    /// repo no one mapped being nobody's (M.ORCH-T5712, M.ORCH-T5713); null for one of the owner's own. When the roster, the orgs or the
    /// settings can't be read the call fails.</summary>
    public static KeptNode? Kept(Func<RosterBody?>? roster, Func<OrgDirectory>? orgs, Func<OrchestratorSettings?>? settings, string machine)
    {
        if (Keepers(roster?.Invoke(), machine) is not { } keepers) throw Unknown();
        if (keepers.Count == 0) return null;
        if (keepers.Count > 1 || keepers[0].Length == 0) throw GatewayHubStore.Refused("the roster doesn't name this node's one keeper");
        if (settings?.Invoke() is not { } set || orgs is null) throw Unknown();
        OrgRouting routing;
        try { routing = new(orgs(), set.RepoOrgs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or DbException) { throw Unknown(); }
        // A login no org names would count as the default org's, and that org's repos are the owner's.
        if (!routing.Orgs.Members.Any(m => m.IsClaude && m.Login == keepers[0])) throw GatewayHubStore.Refused("this node's keeper isn't in an org");
        return new(keepers[0], () => routing, _ => null);
    }

    private static MeshStoreException Unknown() => new(MeshStoreException.Unavailable, "the hub can't tell which repos this node may see");

    [GeneratedRegex(@"\b(?:(?:[A-Z]\.)?[A-Z][A-Z0-9]*-(?:T\d+|(?:US|EPIC)-[A-Z0-9-]*[A-Z0-9])|MS-\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ItemIds();

    // The library's own pattern for the links it makes from a summary (TicketsDb.BlockedBy).
    [GeneratedRegex(@"blocked by (?<id>(?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BlockedBy();
}
