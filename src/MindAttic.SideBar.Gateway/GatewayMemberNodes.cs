using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Gateway;

/// <summary>
/// Scope <c>member-node</c> on this gateway (M.ORCH-T5004, docs/contracts/GATEWAY_SCOPES.md): who is at the other end of a link to or
/// from a kept node, and which CLIs such a link may show. Whose machine either end is comes from <paramref name="self"/> (this node's own
/// certificate) and the signed <paramref name="roster"/>, asked again for every call and every check of an open stream; nothing the
/// caller says counts. What can't be told is refused.
/// </summary>
/// <param name="unreadable">Whether there is a roster here that can't be read, so nobody can say whose machines are whose.</param>
/// <param name="orgs">The orgs and the repo-to-org map; null when they can't be read now.</param>
internal sealed class MemberNodes(Func<NodeOwnership> self, Func<RosterBody?> roster, Func<bool> unreadable, Func<OrgRouting?> orgs)
{
    /// <summary>How long one reading of this node's certificate, and of the orgs, is used: as the ACL's, a moment, and a little longer
    /// for the orgs, which a spoke asks its hub for.</summary>
    private static readonly TimeSpan OwnershipFor = TimeSpan.FromSeconds(1), OrgsFor = TimeSpan.FromSeconds(5);

    private readonly Lock gate = new();
    private (DateTime Until, NodeOwnership? Value) ownership;
    private (DateTime Until, OrgRouting? Value) routing;

    /// <summary>The live gateway's, over <paramref name="store"/>'s settings and orgs.</summary>
    public static MemberNodes Live(JsonStore store)
    {
        var held = new RosterStore(RosterStore.DefaultFile);
        return new(NodeOwnership.Here, () => held.Roster, () => held.Unreadable, () =>
        {
            try { return store.TryLoadSettings(out var settings) ? new OrgRouting(store.Db.LoadOrgs(), settings.RepoOrgs) : null; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        });
    }

    private NodeOwnership Self
    {
        get
        {
            lock (gate)
            {
                if (ownership.Value is null || DateTime.UtcNow >= ownership.Until) ownership = (DateTime.UtcNow + OwnershipFor, self());
                return ownership.Value;
            }
        }
    }

    private OrgRouting? Orgs
    {
        get
        {
            lock (gate)
            {
                if (DateTime.UtcNow >= routing.Until) routing = (DateTime.UtcNow + OrgsFor, orgs());
                return routing.Value;
            }
        }
    }

    /// <summary>The link from <paramref name="machine"/> when either end is kept; null when neither is, or it can't be told.</summary>
    public MemberNodeLink? Link(string? machine) =>
        string.IsNullOrWhiteSpace(machine) ? null : MemberNodeLink.Of(Self, roster(), machine, DateTimeOffset.UtcNow);

    /// <summary>The principal of a call or stream from <paramref name="machine"/> over a link with a kept node on it; null when it can't
    /// be told whose, and then nothing is served.</summary>
    public GatewayPrincipal? Principal(string? machine) =>
        Link(machine) is { } link ? new(link.Keeper, GatewayScopes.MemberNode, DateTime.MaxValue, TermPeerKeys.Normalize(machine)) : null;

    /// <summary>Why <paramref name="machine"/> may not act here as the owner's own peer, or null when it may: this node is kept, or that
    /// one is. A peer key or token from before either was kept stops here.</summary>
    public string? PeerRefusal(string machine)
    {
        if (Self.Refusal("calls as one of the owner's machines") is { } why) return why;
        if (roster() is not { } body) return unreadable() ? "this machine's mesh roster can't be read, so it can't tell whose machine that is" : null;
        return body.IsKept(machine, DateTimeOffset.UtcNow) ? $"{machine} is a member's own machine" : null;
    }

    /// <summary>
    /// The most <paramref name="who"/>, a <c>member-node</c> principal, may do with <paramref name="session"/>. Only a CLI in a repo
    /// mapped to the keeper's org is ever theirs to see (<see cref="Works"/>), whatever a grant says. Then, for a call from a member's own
    /// machine, what <paramref name="grants"/> gives that member; for one of the owner's machines calling the member's own, watch, and
    /// interact while the keeper's grant to that machine lasts.
    /// </summary>
    public GatewayDecision Decide(IGatewayGrants grants, string owner, GatewayPrincipal who, TermSessionRecord session, string? sessionAccount)
    {
        var none = new GatewayDecision(GatewayAccess.None);
        if (who.Peer is not { } machine || Link(machine) is not { } link || !Same(link.Keeper, who.Subject) || !Works(link.Keeper, session)) return none;
        // Only the keeper's own grant counts, so this gateway's owner, who makes the grants here, has to be the keeper.
        if (!link.CallerKept) return new(Same(owner, link.Keeper) && grants.NodeMayType(machine, session) ? GatewayAccess.Interact : GatewayAccess.Watch);
        // The owner's name on a member's machine would read as the owner: it is only ever the keeper's other machine, watching.
        if (Same(who.Subject, owner)) return Same(Self.Keeper, who.Subject) ? new(GatewayAccess.Watch) : none;
        return grants.Decide(who.Subject, session, sessionAccount);
    }

    /// <summary>The login <paramref name="who"/> is told <paramref name="session"/> runs on: on a member's own machine only the keeper's own,
    /// since they may have others there that are nobody else's business.</summary>
    public string? ListedLogin(GatewayPrincipal who, TermSessionRecord session) =>
        who.Scope != GatewayScopes.MemberNode || Link(who.Peer) is { CallerKept: true } || Same(session.Login, who.Subject) ? session.Login : null;

    /// <summary>Whether <paramref name="session"/> is a CLI in a repo mapped to <paramref name="keeper"/>'s org, both by its folder and by what
    /// it was started for. A repo no one mapped is the default org's to dispatch, but could as well be someone's own, so here it is
    /// nobody's: the rule a kept node publishes by (M.ORCH-T5006).</summary>
    internal bool Works(string keeper, TermSessionRecord session)
    {
        if (session.IsMenu || string.IsNullOrWhiteSpace(session.Cwd) || Orgs is not { } all) return false;
        var org = all.OrgOfLogin(keeper);
        bool Mapped(string? repo) => !string.IsNullOrWhiteSpace(repo)
            && all.RepoOrgs.FirstOrDefault(kv => kv.Key.Equals(repo.Trim(), StringComparison.OrdinalIgnoreCase)).Value is { } id
            && all.Orgs.Find(id.Trim())?.Id == org;
        return Mapped(Path.GetFileName(Path.TrimEndingDirectorySeparator(session.Cwd.Trim()))) && (string.IsNullOrWhiteSpace(session.Repo) || Mapped(session.Repo));
    }

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
