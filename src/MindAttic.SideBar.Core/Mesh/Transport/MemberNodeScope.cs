namespace MindAttic.SideBar.Mesh.Transport;

/// <summary>
/// What crosses a link to or from a kept node (M.ORCH-T5004, docs/contracts/GATEWAY_SCOPES.md): scope <c>member-node</c>, never
/// <c>peer</c>. These lists are the whole of it, on both ends and in both directions. A channel kind, rpc method or route that isn't
/// here is refused, so one added later is closed to a kept node until someone lists it.
/// </summary>
public static class MemberNodeScope
{
    /// <summary>The channel kinds. <see cref="ChannelKinds.Rpc"/> and <see cref="ChannelKinds.Gateway"/> carry only what
    /// <see cref="RpcMethods"/> and <see cref="AllowsRoute"/> say.</summary>
    private static readonly HashSet<string> Channels = new(StringComparer.Ordinal)
        { ChannelKinds.Roster.Name, ChannelKinds.Rpc.Name, ChannelKinds.Gateway.Name, ChannelKinds.TermStream.Name };

    /// <summary>The rpc methods: the health, a look at a CLI it may watch, and the hub's operations, each of which judges its caller
    /// itself. <see cref="PeerRpc.CliAnswer"/> and <see cref="PeerRpc.CliReply"/> aren't here: they type as this machine's own viewer,
    /// past the keyboard gap a member's typing keeps, so a kept node types over a term stream alone. Nor are <c>store.agents.read</c> and
    /// <c>store.ui.since</c>: the hub answers them with every machine's CLIs, those outside the keeper's org too. Nor is
    /// <c>store.ui.flush</c>: the hub takes any shared key, and a <c>queue/</c> row is a prompt its CLI's host types. Nor are
    /// <c>store.pins.set</c> and <c>store.pins.clear</c>: a pin steers the owner's machines and logins too (M.ORCH-T5712).
    /// Nor is <c>store.pushes.record</c>: the owner's machines pull on a recorded push (M.ORCH-T5713).</summary>
    private static readonly HashSet<string> RpcMethods = new(StringComparer.Ordinal)
    {
        PeerRpc.Health, PeerRpc.CliPeek,
        "store.schema", "store.now",
        "store.claim", "store.renew", "store.release", "store.mayClose", "store.closeRefusal", "store.claims.read", "store.heartbeat", "store.recovered",
        "store.members.read", "store.members.serve", "store.members.nonce", "store.members.nonceMatches", "store.members.spendNonce", "store.peers.read",
        "store.agents.publish", "store.accounts.publish", "store.accounts.read", "store.builds.report", "store.builds.read",
        "store.burn.publishAndRead", "store.burn.read", "store.logins.publish", "store.logins.usage", "store.logins.read",
        "store.resources.publish", "store.resources.read", "store.stats.publish", "store.stats.read",
        "store.org.snapshot", "store.org.write", "store.databases.read", "store.databases.upsert",
        "store.tickets.list", "store.tickets.show", "store.tickets.queue", "store.tickets.new", "store.tickets.note", "store.tickets.link",
        "store.tickets.level", "store.tickets.priority", "store.tickets.label", "store.tickets.describe", "store.tickets.changes",
        "store.activity.append", "store.pins.read", "store.pushes.latest",
    };

    public static bool AllowsChannel(ChannelKind kind) => Channels.Contains(kind.Name);

    public static bool AllowsRpc(string method) => RpcMethods.Contains(method);

    /// <summary>Whether a call over the gateway channel may ask <paramref name="method"/> <paramref name="path"/> (without its query):
    /// the list of CLIs, and nothing else. A CLI's screen is the term-stream channel's.</summary>
    public static bool AllowsRoute(string method, string path) =>
        path == "/sessions" && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Whose link one with a kept node on either end is (M.ORCH-T5004): <paramref name="Keeper"/> is the subject of its
/// <c>member-node</c> scope, and <paramref name="CallerKept"/> says whose machine asks: the keeper's own, or, on the keeper's own
/// machine, one of the owner's.
/// </summary>
public sealed record MemberNodeLink(string Keeper, bool CallerKept)
{
    /// <summary>The link from <paramref name="machine"/> to a node that is <paramref name="self"/>, as the signed roster names it at
    /// <paramref name="now"/>; null when neither end is kept, or when anything needed to tell isn't known.</summary>
    public static MemberNodeLink? Of(NodeOwnership self, RosterBody? roster, string machine, DateTimeOffset now)
    {
        if (!self.Known || roster is null) return null;
        var keepers = roster.Members.Where(m => string.Equals(m.Machine.Trim(), machine.Trim(), StringComparison.OrdinalIgnoreCase) && !roster.Refuses(m.NodeId, now))
            .Select(m => m.Keeper).Distinct(StringComparer.Ordinal).ToList();
        if (keepers.Count != 1) return null;
        if (keepers[0] is { } caller) return NodeCertificate.IsKeeper(caller) ? new(caller, true) : null;
        return NodeCertificate.IsKeeper(self.Keeper) ? new(self.Keeper!, false) : null;
    }
}
