using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4285: a join over a mesh link is throttled and audited as <c>POST /mesh/join</c> is, counted by the link's
/// node where the route counts the address.</summary>
public sealed class MeshJoinLinkThrottleTests
{
    private static readonly string KeyForPeer = TermPeerKeys.Prefix + "for-the-peer";
    private static readonly string Minted = TermPeerKeys.Prefix + "minted-for-rig";

    private sealed class Admission : IMeshJoin
    {
        public int Exit { get; set; }
        public string Output { get; set; } = "";
        public int Asked { get; private set; }
        public string? SelfUser() => throw new InvalidOperationException("no whois over a link");
        public string? UserOf(string address) => throw new InvalidOperationException("no whois over a link");
        public Task<(int ExitCode, string Output)> AdmitAsync(string machine, string nonce, string peerKeyForYou, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult((Exit, Output));
        }
        public Task<bool> RemoveAsync(string machine, CancellationToken ct) => Task.FromResult(false);
    }

    private static RosterBody Roster() =>
        new("mesh", 1,
        [
            new RosterMember("node-rig", "rig", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test"),
            new RosterMember("node-omni", "omni", [RosterMember.Node], "", DateTimeOffset.UtcNow, "test"),
        ], []);

    private static JsonObject Params(string machine = "rig") => new() { ["machine"] = machine, ["nonce"] = "ab12", ["peerKeyForYou"] = KeyForPeer };

    private static string? Error(JsonNode? answer) => answer?["error"]?.GetValue<string>();

    [Test]
    public async Task Refused_joins_block_that_links_node_and_no_other()
    {
        var join = new Admission { Exit = 2, Output = "the nonce on rig's mesh_members row was already used; join again\n" };
        var throttle = new LoginThrottle();
        var audited = new List<(string From, string Why)>();

        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            Assert.That(Error(await GatewayPeerRpc.JoinAsync(join, Roster(), "node-rig", Params(), null, CancellationToken.None, throttle, (from, why) => audited.Add((from, why)))),
                Is.EqualTo("the nonce on rig's mesh_members row was already used; join again"));

        var blocked = await GatewayPeerRpc.JoinAsync(join, Roster(), "node-rig", Params(), null, CancellationToken.None, throttle, (from, why) => audited.Add((from, why)));

        Assert.That(Error(blocked), Is.EqualTo(GatewayPeerRpc.Throttled));
        Assert.That(join.Asked, Is.EqualTo(LoginThrottle.MaxFailures), "a blocked node's join is never checked");
        Assert.That(audited, Has.Count.EqualTo(LoginThrottle.MaxFailures));
        Assert.That(audited, Has.All.EqualTo(("link:node-rig", "mesh join: the nonce on rig's mesh_members row was already used; join again")));

        join.Exit = 0;
        join.Output = "Admitted omni.\n" + Minted + "\n";
        var other = await GatewayPeerRpc.JoinAsync(join, Roster(), "node-omni", Params("omni"), null, CancellationToken.None, throttle);
        Assert.That(other?["peerKey"]?.GetValue<string>(), Is.EqualTo(Minted));
    }

    [Test]
    public async Task An_admitted_join_does_not_count_and_a_refused_link_is_audited_without_a_key()
    {
        var join = new Admission { Exit = 0, Output = "Admitted rig.\n" + Minted + "\n" };
        var throttle = new LoginThrottle();
        var audited = new List<(string From, string Why)>();

        for (var i = 0; i < LoginThrottle.MaxFailures * 2; i++)
            Assert.That(Error(await GatewayPeerRpc.JoinAsync(join, Roster(), "node-rig", Params(), null, CancellationToken.None, throttle, (from, why) => audited.Add((from, why)))), Is.Null);
        Assert.That(audited, Is.Empty);

        Assert.That(Error(await GatewayPeerRpc.JoinAsync(join, Roster(), "node-rig", Params("omni"), null, CancellationToken.None, throttle, (from, why) => audited.Add((from, why)))), Is.Not.Empty);
        Assert.That(audited, Has.Count.EqualTo(1));
        Assert.That(audited[0].From, Is.EqualTo("link:node-rig"));
        Assert.That(audited[0].Why, Does.StartWith("mesh join: ").And.Not.Contain(TermPeerKeys.Prefix));
    }
}
