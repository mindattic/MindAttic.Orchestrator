using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5168 (docs/contracts/HUB_STORE.md): two spokes' claims, renewals and closes through the hub's own handlers over a
/// fake link, the shared rows in memory. The SQL itself is <see cref="MeshClaimsTests"/>'.</summary>
public sealed class HubClaimsTests
{
    private const string Ticket = "TEST-T1";
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static readonly RosterBody Roster = new("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-third", "third")], []);

    private FakeRows rows = null!;
    private GatewayHubStore hub = null!;

    [SetUp]
    public void SetUp()
    {
        rows = new();
        hub = new(() => Roster, "node-hub", Options, new Dictionary<string, HubStoreOp>(GatewayHubClaims.Ops(rows.For)));
    }

    /// <summary>A spoke whose link is <paramref name="node"/>'s; params and answers go through their JSON text, as on the wire.</summary>
    private HubMeshStore Spoke(string node, int loseAnswers = 0, int retries = 0) => new(async (method, args, cancel) =>
    {
        var answer = await hub.Methods[method](node, JsonNode.Parse(args!.ToJsonString()), cancel);
        if (loseAnswers-- > 0) throw new IOException("dropped");
        return answer is null ? null : JsonNode.Parse(answer.ToJsonString());
    }, Options) { ClaimRetries = retries };

    private static string Id() => Guid.NewGuid().ToString();

    [Test]
    public async Task A_claim_is_the_links_machines_and_a_second_node_is_told_who_holds_it()
    {
        var grant = await Spoke("node-omni").ClaimAsync(Id(), new(Ticket, "Repo", 42, "s1", "me", Protocol: 3));
        var other = await Spoke("node-third").ClaimAsync(Id(), new(Ticket));

        Assert.That((grant.Granted, grant.Holder), Is.EqualTo((true, "omni")));
        Assert.That(rows.LastAsk, Is.EqualTo(new ClaimAsk(Ticket)));
        Assert.That((other.Granted, other.Holder, other.HolderCli), Is.EqualTo((false, "omni", (int?)42)));
        Assert.That((await Spoke("node-omni").HeldHereAsync()).Single().Generation, Is.EqualTo(grant.Generation));
        Assert.That(await Spoke("node-third").HeldHereAsync(), Is.Empty);
        Assert.That((await Spoke("node-third").HolderAsync(Ticket))!.Machine, Is.EqualTo("omni"));
        Assert.That(await Spoke("node-third").HolderAsync("TEST-T2"), Is.Null);
    }

    [Test]
    public async Task A_stale_generation_neither_renews_releases_nor_closes()
    {
        var (omni, third) = (Spoke("node-omni"), Spoke("node-third"));
        var old = await omni.ClaimAsync(Id(), new(Ticket, Cli: 1));
        Assert.That(await omni.RenewAsync(Id(), Ticket, old.Generation), Is.True);
        Assert.That(await omni.MayCloseAsync(Ticket, old.Generation), Is.True);

        rows.Lapse(Ticket);
        var now = await third.ClaimAsync(Id(), new(Ticket, Cli: 2));

        Assert.That(now.Generation, Is.GreaterThan(old.Generation));
        Assert.That(await omni.RenewAsync(Id(), Ticket, old.Generation), Is.False);
        Assert.That(await omni.ReleaseAsync(Id(), Ticket, old.Generation), Is.False);
        Assert.That(await omni.MayCloseAsync(Ticket, old.Generation), Is.False);
        Assert.That(await omni.MayCloseAsync(Ticket, now.Generation), Is.False, "the newest generation is the other node's");
        Assert.That(await third.MayCloseAsync(Ticket, now.Generation), Is.True);
    }

    [Test]
    public async Task A_claim_whose_answer_was_lost_is_sent_again_and_made_once()
    {
        var grant = await Spoke("node-omni", loseAnswers: 1, retries: 1).ClaimAsync(Id(), new(Ticket));
        Assert.That((grant.Granted, rows.Claims), Is.EqualTo((true, 1)));
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => Spoke("node-omni", loseAnswers: 1).ClaimAsync(Id(), new(Ticket)))!.Reason,
            Is.EqualTo(MeshStoreException.Unavailable));
    }

    [Test]
    public async Task Whether_the_holding_cli_is_gone_is_judged_on_the_spoke()
    {
        var granted = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        rows.Check = new("held by another CLI", 42, granted);
        (int, DateTime?)? asked = null;
        var omni = Spoke("node-omni");

        Assert.That(await omni.CloseRefusalAsync(Ticket, "s2", (pid, at) => { asked = (pid, at); return false; }), Is.EqualTo("held by another CLI"));
        Assert.That(asked, Is.EqualTo(((int, DateTime?)?)(42, granted)));
        Assert.That(await omni.CloseRefusalAsync(Ticket, "s2", (_, _) => true), Is.Null);
        rows.Check = new("claimed on third");
        Assert.That(await omni.CloseRefusalAsync(Ticket, "s2", (_, _) => true), Is.EqualTo("claimed on third"));
        rows.Check = null;
        Assert.That(await omni.CloseRefusalAsync(Ticket, "s2"), Is.Null);
    }

    [Test]
    public void An_unreachable_hub_or_an_unreadable_answer_grants_and_closes_nothing()
    {
        foreach (var store in new HubMeshStore[] { new(null, Options), new((_, _, _) => throw new IOException("down"), Options),
                     new((_, _, _) => Task.FromResult<JsonNode?>(new JsonObject()), Options), new((_, _, _) => Task.FromResult<JsonNode?>(null), Options) })
        {
            AsyncTestDelegate[] calls = [() => store.ClaimAsync(Id(), new(Ticket)), () => store.RenewAsync(Id(), Ticket, 1), () => store.MayCloseAsync(Ticket, 1),
                () => store.CloseRefusalAsync(Ticket, "s1"), () => store.HeldHereAsync(), () => store.HolderAsync(Ticket)];
            foreach (var call in calls)
                Assert.That(Assert.ThrowsAsync<MeshStoreException>(call)!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        }
    }

    [Test]
    public void Params_that_arent_a_claim_are_refused()
    {
        JsonObject Args(string? ticket, JsonNode? protocol) => new() { ["requestId"] = Id(), ["ticket"] = ticket, ["protocol"] = protocol };
        foreach (var args in new[] { Args(null, 1), Args(new string('x', 65), 1), Args(Ticket, null), Args(Ticket, "1"), Args(Ticket, 1.5) })
            Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => hub.Methods[HubMeshStore.Claim]("node-omni", args, default))!.Reason,
                Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows.Claims, Is.Zero);
    }

    /// <summary>One table of claims shared by every machine's store.</summary>
    private sealed class FakeRows
    {
        private readonly Dictionary<string, (string? Machine, int? Cli, long Generation)> rows = [];

        public int Claims;
        public ClaimAsk? LastAsk;
        public MeshClaims.CloseCheck? Check;

        public void Lapse(string ticket) => rows[ticket] = rows[ticket] with { Machine = null };

        public IMeshClaimStore For(string machine) => new Store(this, machine);

        private sealed class Store(FakeRows all, string machine) : IMeshClaimStore
        {
            private bool Holds(string ticket, long generation) => all.rows.TryGetValue(ticket, out var r) && r.Machine == machine && r.Generation == generation;

            public Task<MeshClaims.Grant> ClaimAsync(string requestId, ClaimAsk ask, CancellationToken cancel = default)
            {
                all.Claims++;
                all.LastAsk = ask;
                var had = all.rows.GetValueOrDefault(ask.Ticket);
                if (had.Machine is { } holder && holder != machine) return Task.FromResult(new MeshClaims.Grant(false, had.Generation, holder, had.Cli, null));
                all.rows[ask.Ticket] = (machine, ask.Cli, had.Generation + 1);
                return Task.FromResult(new MeshClaims.Grant(true, had.Generation + 1, machine, ask.Cli, DateTime.UtcNow.AddMinutes(10)));
            }

            public Task<bool> RenewAsync(string requestId, string ticket, long generation, CancellationToken cancel = default) => Task.FromResult(Holds(ticket, generation));

            public Task<bool> ReleaseAsync(string requestId, string ticket, long generation, CancellationToken cancel = default)
            {
                var held = Holds(ticket, generation);
                if (held) all.Lapse(ticket);
                return Task.FromResult(held);
            }

            public Task<bool> MayCloseAsync(string ticket, long generation, CancellationToken cancel = default) => Task.FromResult(Holds(ticket, generation));
            public Task<MeshClaims.CloseCheck?> CloseCheckAsync(string ticket, string? session, CancellationToken cancel = default) => Task.FromResult(all.Check);

            public Task<IReadOnlyList<MeshClaims.Held>> HeldHereAsync(int freshSeconds = 0, CancellationToken cancel = default) =>
                Task.FromResult<IReadOnlyList<MeshClaims.Held>>([.. all.rows.Where(r => r.Value.Machine == machine)
                    .Select(r => new MeshClaims.Held(r.Key, r.Value.Cli, null, r.Value.Generation, null))]);

            public Task<ClaimHolder?> HolderAsync(string ticket, CancellationToken cancel = default) =>
                Task.FromResult(all.rows.TryGetValue(ticket, out var r) ? new ClaimHolder(r.Machine, r.Cli, r.Generation, null) : null);

            public Task<ClaimEpoch> EpochAsync(CancellationToken cancel = default) => Task.FromResult(new ClaimEpoch(0, null));
            public Task<int> NewestProtocolAsync(CancellationToken cancel = default) => Task.FromResult(1);
            public Task RecoveredAsync(string requestId, CancellationToken cancel = default) => Task.CompletedTask;
        }
    }
}
