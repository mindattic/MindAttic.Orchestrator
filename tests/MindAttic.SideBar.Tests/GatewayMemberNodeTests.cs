using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>Scope <c>member-node</c> (M.ORCH-T5004, docs/contracts/GATEWAY_SCOPES.md): whose link it is, which CLIs it may see, and what
/// it carries.</summary>
public sealed class GatewayMemberNodeTests
{
    private const string Owner = "owner@example.com", Keeper = "amy@example.com";
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly NodeOwnership Owners = new(true, null), Kept = new(true, Keeper), Unknown = new(false, null);

    private static RosterMember Member(string machine, string? keeper, string? node = null) =>
        new(node ?? "node-" + machine, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test", Keeper: keeper);

    private static RosterBody Roster(params RosterMember[] members) => new("mesh", 1, [.. members], []);

    private static readonly RosterBody Mesh = Roster(Member("omni", null), Member("amypc", Keeper), Member("bobpc", "bob@example.com"));

    private static OrgRouting Orgs => new(new OrgDirectory([new Organization("default", "Default"), new Organization("other", "Other")],
        [new OrgMember("default", "Amy", Keeper)]), new Dictionary<string, string> { ["Org.Repo"] = "default", ["Other.Repo"] = "other" });

    private static MemberNodes Nodes(NodeOwnership self, RosterBody? roster = null, bool unreadable = false, Func<OrgRouting?>? orgs = null) =>
        new(() => self, () => unreadable ? null : roster ?? Mesh, () => unreadable, orgs ?? (() => Orgs));

    private static TermSessionRecord Cli(string repo, string? login = Keeper) => new()
    {
        Id = "s1", HostPid = 1, Pipe = TermProtocol.PipeName("s1"), Title = "a session", Repo = repo, Cwd = Path.Combine(Path.GetTempPath(), repo),
        Login = login, Cols = 120, Rows = 30, StartedUtc = Now,
    };

    /// <summary>Grants from a snapshot, as the gateway's own read them.</summary>
    private sealed class Acl(string owner, params TermAclGrant[] grants) : IGatewayGrants
    {
        private readonly TermGatewayAclSnapshot snapshot = new() { Members = [new(Keeper, "Amy")], Logins = [new(Keeper, "default", "Amy")], Grants = [.. grants] };
        public GatewayAccess AccessTo(string viewer, TermSessionRecord session) => AclGrants.Evaluate(snapshot, owner, viewer, session, Now);
        public bool NodeMayType(string machine, TermSessionRecord session) => AclGrants.NodeMayType(snapshot, owner, machine, session, Now);
    }

    private static GatewayAccess Access(MemberNodes nodes, string machine, IGatewayGrants grants, string owner, TermSessionRecord cli) =>
        nodes.Principal(machine) is { } who ? nodes.Decide(grants, owner, who, cli, null).Access : GatewayAccess.None;

    [Test]
    public void A_link_with_a_kept_node_has_its_keeper_as_subject_and_never_the_owner()
    {
        var inbound = Nodes(Owners).Principal("AMYPC");
        Assert.That((inbound?.Subject, inbound?.Scope, inbound?.Peer), Is.EqualTo((Keeper, GatewayScopes.MemberNode, "amypc")));
        Assert.That(Nodes(Kept).Principal("omni")?.Subject, Is.EqualTo(Keeper), "the owner's machine calling hers");
        Assert.That(Nodes(Owners).Principal("omni"), Is.Null, "two of the owner's machines have no such link");
    }

    [Test]
    public void Who_cannot_be_told_is_refused()
    {
        Assert.That(Nodes(Unknown).Principal("amypc"), Is.Null);
        Assert.That(Nodes(Owners, unreadable: true).Principal("amypc"), Is.Null);
        Assert.That(Nodes(Kept).Principal("stranger"), Is.Null);
        Assert.That(Nodes(Owners, Roster(Member("amypc", Keeper), Member("amypc", null, "node-2"))).Principal("amypc"), Is.Null, "one name, two keepers");
    }

    [Test]
    public void A_peer_key_or_token_from_before_is_refused_to_and_from_a_kept_node_only()
    {
        Assert.That(Nodes(Owners).PeerRefusal("omni"), Is.Null);
        Assert.That(Nodes(Owners).PeerRefusal("not-in-the-roster-yet"), Is.Null, "as before, its key decides");
        Assert.That(Nodes(Owners).PeerRefusal("amypc"), Is.Not.Null);
        Assert.That(Nodes(Kept).PeerRefusal("omni"), Is.Not.Null);
        Assert.That(Nodes(Unknown).PeerRefusal("omni"), Is.Not.Null);
        Assert.That(Nodes(Owners, unreadable: true).PeerRefusal("omni"), Is.Not.Null);
    }

    [Test]
    public void A_member_watches_the_orgs_clis_on_the_owners_node_and_types_by_grant()
    {
        var nodes = Nodes(Owners);
        var grant = new TermAclGrant(Owner, Keeper, "", GatewayScopes.Interact, Now.AddHours(1));
        Assert.That(Access(nodes, "amypc", new Acl(Owner), Owner, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Watch));
        Assert.That(Access(nodes, "amypc", new Acl(Owner, grant), Owner, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Interact));
        Assert.That(Access(nodes, "amypc", new Acl(Owner, grant with { ExpiresUtc = Now.AddMinutes(-1) }), Owner, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Watch));
        Assert.That(Access(nodes, "bobpc", new Acl(Owner), Owner, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.None), "not an active member");
    }

    [TestCase("Other.Repo")]
    [TestCase("Unmapped.Repo")]
    public void A_cli_outside_the_keepers_org_is_nobodys_even_with_a_grant(string repo)
    {
        var grant = new TermAclGrant(Owner, Keeper, "", GatewayScopes.Interact, Now.AddHours(1));
        Assert.That(Access(Nodes(Owners), "amypc", new Acl(Owner, grant), Owner, Cli(repo)), Is.EqualTo(GatewayAccess.None));
        Assert.That(Access(Nodes(Kept), "omni", new Acl(Keeper), Keeper, Cli(repo)), Is.EqualTo(GatewayAccess.None));
        Assert.That(Access(Nodes(Owners, orgs: () => null), "amypc", new Acl(Owner, grant), Owner, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.None), "the orgs can't be read");
    }

    [Test]
    public void The_owners_machine_types_on_a_kept_node_only_by_its_keepers_grant()
    {
        var nodes = Nodes(Kept);
        var grant = new TermAclGrant(Keeper, "node:omni", "", GatewayScopes.Interact, Now.AddHours(1));
        Assert.That(Access(nodes, "omni", new Acl(Keeper), Keeper, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Watch), "never as this gateway's owner");
        Assert.That(Access(nodes, "omni", new Acl(Keeper, grant), Keeper, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Interact));
        Assert.That(Access(nodes, "omni", new Acl(Keeper, grant with { ExpiresUtc = null }), Keeper, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Watch), "a grant has an end");
        Assert.That(Access(nodes, "omni", new Acl(Keeper, grant with { Viewer = "node:snowcrash" }), Keeper, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Watch));
        Assert.That(Access(nodes, "omni", new Acl(Owner, grant with { Owner = Owner }), Owner, Cli("Org.Repo")), Is.EqualTo(GatewayAccess.Watch), "not the keeper's grant");
    }

    [Test]
    public void A_change_of_keeper_ends_what_the_old_one_had()
    {
        var roster = Mesh;
        var nodes = new MemberNodes(() => Owners, () => roster, () => false, () => Orgs);
        var who = nodes.Principal("amypc")!;
        Assert.That(nodes.Decide(new Acl(Owner), Owner, who, Cli("Org.Repo"), null).Access, Is.EqualTo(GatewayAccess.Watch));
        roster = Roster(Member("amypc", "bob@example.com"));
        Assert.That(nodes.Decide(new Acl(Owner), Owner, who, Cli("Org.Repo"), null).Access, Is.EqualTo(GatewayAccess.None));
        roster = Roster();
        Assert.That(nodes.Decide(new Acl(Owner), Owner, who, Cli("Org.Repo"), null).Access, Is.EqualTo(GatewayAccess.None));
    }

    [Test]
    public void The_scope_cannot_be_asked_for_and_gives_nothing_by_itself()
    {
        Assert.That(GatewayScopes.MayAskFor("Member-Node"), Is.False);
        Assert.That(GatewayScopes.CanInteract(GatewayScopes.MemberNode), Is.False);
        Assert.That(GatewayScopes.ToAccess(GatewayScopes.MemberNode), Is.EqualTo(GatewayAccess.None));
        var tokens = new GatewayTokens(new byte[32]);
        Assert.Throws<ArgumentException>(() => tokens.Issue(Keeper, GatewayScopes.MemberNode, TimeSpan.FromMinutes(1)));
        Assert.That(tokens.Validate(tokens.Issue(Keeper, GatewayScopes.MemberNode, TimeSpan.FromMinutes(1), "amypc").Token)?.Peer, Is.EqualTo("amypc"));
    }

    [Test]
    public void Only_what_is_listed_crosses_the_link()
    {
        Assert.That(new[] { ChannelKinds.Roster, ChannelKinds.Rpc, ChannelKinds.Gateway, ChannelKinds.TermStream }.All(MemberNodeScope.AllowsChannel));
        Assert.That(new[] { ChannelKinds.Deploy, ChannelKinds.FileTransfer, ChannelKinds.ChatSession, ChannelKinds.UiSync, ChannelKinds.Capacity, ChannelKinds.DbTunnel }
            .Any(MemberNodeScope.AllowsChannel), Is.False);
        Assert.That(new[] { PeerRpc.CliAnswer, PeerRpc.CliReply, PeerRpc.Capture, PeerRpc.UiDump, PeerRpc.UiLive, PeerRpc.Join, "store.agents.read", "store.ui.since", "store.ui.flush",
                HubMeshStore.MailSend, HubMeshStore.PinsSet, HubMeshStore.PinsClear, HubMeshStore.PushesRecord, "store.added.later" }
            .Any(MemberNodeScope.AllowsRpc), Is.False);
        Assert.That(MemberNodeScope.AllowsRpc(HubMeshStore.PinsRead) && MemberNodeScope.AllowsRpc(HubMeshStore.PushesLatest));
        Assert.That(MemberNodeScope.AllowsRoute("GET", "/sessions"));
        foreach (var (method, path) in new[] { ("POST", "/sessions"), ("DELETE", "/sessions/s1"), ("GET", "/sessions/s1/stream"), ("GET", "/chats"), ("POST", "/mesh/poke") })
            Assert.That(MemberNodeScope.AllowsRoute(method, path), Is.False, $"{method} {path}");
    }

    [Test]
    public async Task An_answer_or_reply_from_a_kept_nodes_link_is_refused()
    {
        foreach (var method in new[] { PeerRpc.CliAnswer, PeerRpc.CliReply })
            Assert.That((await GatewayPeerCli.MemberAsync(null!, "amypc", method, new JsonObject { ["id"] = "s1" }, CancellationToken.None))?["error"], Is.Not.Null, method);
    }
}
