using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4243: mesh join's pairing without a code reaches each member over its MindAttic link when <c>mesh.transport</c>
/// selects it, falls back to its <c>/mesh/join</c> under both, and changes nothing under tailscale; the peer admits the machine its
/// link proved, the nonce check kept, and logs neither key.</summary>
public sealed class MeshJoinLinkTests
{
    private static readonly string KeyForPeer = TermPeerKeys.Prefix + "for-the-peer";
    private static readonly string Minted = TermPeerKeys.Prefix + "minted-for-rig";
    private static readonly MeshMembers.Member Omni = new("omni", 1, "1", "https://100.64.0.7:7443", "AB", DateTime.UtcNow, null);

    private static MeshJoin.JoinCall Call(string? key, string? problem, List<string> asked, string name) => (peer, machine, _, _, _) =>
    {
        asked.Add($"{name} {peer.Machine} {machine}");
        return Task.FromResult((key, problem));
    };

    private static Task<(string? PeerKey, string? Problem)> Pair(string transport, MeshJoin.JoinCall link, MeshJoin.JoinCall tailscale) =>
        MeshJoin.Over(transport, link, tailscale)(Omni, "rig", "ab12", KeyForPeer, CancellationToken.None);

    [Test]
    public async Task Under_mindattic_only_the_link_is_asked()
    {
        var asked = new List<string>();
        Assert.That(await Pair("mindattic", Call(Minted, null, asked, "link"), Call("never", null, asked, "tailscale")), Is.EqualTo((Minted, (string?)null)));
        Assert.That(await Pair("mindattic", Call(null, "no mesh link to omni", asked, "link"), Call("never", null, asked, "tailscale")),
            Is.EqualTo(((string?)null, "no mesh link to omni")));
        Assert.That(asked, Is.EqualTo(new[] { "link omni rig", "link omni rig" }));
    }

    [Test]
    public async Task Under_both_the_link_goes_first_and_tailscale_takes_over_when_it_fails()
    {
        var asked = new List<string>();
        Assert.That(await Pair("both", Call(Minted, null, asked, "link"), Call("never", null, asked, "tailscale")), Is.EqualTo((Minted, (string?)null)));
        Assert.That(asked, Is.EqualTo(new[] { "link omni rig" }));

        var overTailscale = TermPeerKeys.Prefix + "over-tailscale";
        Assert.That(await Pair("both", Call(null, "the peer refused the rpc channel", asked, "link"), Call(overTailscale, null, asked, "tailscale")),
            Is.EqualTo((overTailscale, (string?)null)));

        var neither = await Pair("both", Call(null, "no mesh link to omni", asked, "link"), (_, _, _, _, _) => throw new System.Net.Http.HttpRequestException("it can't be reached"));
        Assert.That(neither.PeerKey, Is.Null);
        Assert.That(neither.Problem, Is.EqualTo("it can't be reached; over its mesh link: no mesh link to omni"));
    }

    [Test]
    public async Task Under_tailscale_the_link_is_never_asked()
    {
        var asked = new List<string>();
        Assert.That(await Pair("tailscale", Call("never", null, asked, "link"), Call(Minted, null, asked, "tailscale")), Is.EqualTo((Minted, (string?)null)));
        Assert.That(asked, Is.EqualTo(new[] { "tailscale omni rig" }));
    }

    private sealed class Admits(int exit, string output) : IMeshJoin
    {
        public List<string> Admitted { get; } = [];
        public string? SelfUser() => throw new InvalidOperationException("no whois over a link");
        public string? UserOf(string address) => throw new InvalidOperationException("no whois over a link");
        public Task<(int ExitCode, string Output)> AdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct)
        {
            Admitted.Add($"{machine} {nonce} {peerKeyForYou}");
            return Task.FromResult((exit, output));
        }
        public Task<bool> RemoveAsync(string machine, CancellationToken ct) => Task.FromResult(false);
    }

    private static RosterBody Roster(params RosterRevocation[] revoked) =>
        new("mesh", 1, [new RosterMember("node-rig", "rig", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test")], revoked);

    private static JsonObject Params(string machine = "rig") => new() { ["machine"] = machine, ["nonce"] = "ab12", ["peerKeyForYou"] = KeyForPeer };

    [Test]
    public async Task The_peer_admits_the_machine_its_link_proved_and_logs_neither_key()
    {
        var join = new Admits(0, "Admitted rig.\n" + Minted + "\n");
        var log = new List<string>();

        var answer = await GatewayPeerRpc.JoinAsync(join, Roster(), "node-rig", Params(), log.Add, CancellationToken.None);

        Assert.That(GatewayClient.PeerJoined(answer!.ToJsonString()), Is.EqualTo((Minted, (string?)null)));
        Assert.That(join.Admitted, Is.EqualTo(new[] { $"rig ab12 {KeyForPeer}" }), "the nonce goes to the admission, which checks it");
        Assert.That(log, Has.Count.EqualTo(1));
        Assert.That(string.Join("\n", log), Does.Not.Contain(Minted).And.Not.Contain(KeyForPeer).And.Not.Contain(TermPeerKeys.Prefix));
    }

    [Test]
    public async Task A_link_that_is_not_the_named_machines_admits_nobody()
    {
        var join = new Admits(0, Minted);
        var log = new List<string>();

        foreach (var (roster, node, args) in new (RosterBody?, string, JsonNode?)[]
        {
            (Roster(), "node-rig", Params("omni")),
            (Roster(), "node-other", Params()),
            (null, "node-rig", Params()),
            (Roster(new RosterRevocation("node-rig", "lost", DateTimeOffset.UtcNow.AddMinutes(-1), "test")), "node-rig", Params()),
            (Roster(), "node-rig", null),
            (Roster(), "node-rig", new JsonObject { ["machine"] = "rig", ["nonce"] = "not hex", ["peerKeyForYou"] = KeyForPeer }),
        })
        {
            var answer = await GatewayPeerRpc.JoinAsync(join, roster, node, args, log.Add, CancellationToken.None);
            var (key, problem) = GatewayClient.PeerJoined(answer!.ToJsonString());
            Assert.That(key, Is.Null);
            Assert.That(problem, Is.Not.Empty);
        }
        Assert.That(join.Admitted, Is.Empty);
        Assert.That(string.Join("\n", log), Does.Not.Contain(TermPeerKeys.Prefix));
    }

    [Test]
    public async Task A_refused_nonce_answers_the_admissions_reason()
    {
        var join = new Admits(2, "the nonce on rig's mesh_members row was already used; join again\n");

        var answer = await GatewayPeerRpc.JoinAsync(join, Roster(), "node-rig", Params(), null, CancellationToken.None);

        Assert.That(GatewayClient.PeerJoined(answer!.ToJsonString()), Is.EqualTo(((string?)null, "the nonce on rig's mesh_members row was already used; join again")));
        Assert.That(GatewayClient.PeerJoined("not json").Problem, Does.Contain("wasn't JSON"));
        Assert.That(GatewayClient.PeerJoined("{}").Problem, Does.Contain("held no peer key"));
    }

    [Test]
    public async Task With_no_link_manager_the_join_route_knows_only_roster_machines()
    {
        Assert.That((await GatewayPeerRpc.JoinFor(null, () => null)("rig", Params(), CancellationToken.None)).Known, Is.False);
        Assert.ThrowsAsync<NoPeerLinkException>(() => GatewayPeerRpc.JoinFor(null, () => Roster())("rig", Params(), CancellationToken.None));
    }
}
