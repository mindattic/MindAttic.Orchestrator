using System.Reflection;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Budget;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.Tickets;
using MindAttic.Tickets.Data;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5712: a spoke's pins go through the hub's Gateway with no SQL on the spoke. A retry never undoes what was asked for
/// after it, and a kept node reads its org's repos' pins alone and changes none.</summary>
public sealed class GatewayHubPinsTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };
    private static readonly DateTime At = new(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc);
    private static readonly MeshPins.Presence There = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "snowcrash", "omni", "kept" },
        new HashSet<string> { MeshLogins.Grid.Key("omni", "ryan@x.com"), MeshLogins.Grid.Key("snowcrash", "amy@x.com"), MeshLogins.Grid.Key("kept", "jordan@x.com") });

    /// <summary>The hub's pins and kept answers in memory, in place of its SQL Server.</summary>
    private sealed class Rows : IMeshHubRequests
    {
        public Dictionary<string, MeshPins.Pin> Pins { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<Guid, MeshHubAnswer> Answers { get; } = [];
        public Task<MeshHubAnswer?> FindAsync(Guid requestId) => Task.FromResult(Answers.GetValueOrDefault(requestId));
        public Task KeepAsync(Guid requestId, MeshHubAnswer answer) => throw new InvalidOperationException("a pin write keeps its own answer");
    }

    /// <summary>The store opened as one machine; only the pins answer.</summary>
    public class FakeStore : DispatchProxy
    {
        private string machine = "";
        private MeshHubAnswer? asked;
        private Rows rows = null!;

        internal static IMeshStore For(string machine, MeshHubAnswer? asked, object rows)
        {
            var store = Create<IMeshStore, FakeStore>();
            var fake = (FakeStore)(object)store;
            (fake.machine, fake.asked, fake.rows) = (machine, asked, (Rows)rows);
            return store;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IMeshStore.PinSetAsync):
                    var (kind, target) = MeshPins.TargetOf((string)args![1]!);
                    var pin = rows.Pins[target] = new(kind, target, (string?)args[2], (string?)args[3], machine, At, (bool)args[4]!, args[5] is int m ? At.AddMinutes(m) : null);
                    Keep((string)args[0]!, MeshPins.AnswerOf(pin));
                    return Task.FromResult(pin);
                case nameof(IMeshStore.PinClearAsync):
                    var cleared = rows.Pins.Remove(MeshPins.TargetOf((string)args![1]!).Target);
                    Keep((string)args[0]!, MeshPins.AnswerOf(cleared));
                    return Task.FromResult(cleared);
                case nameof(IMeshStore.PinsAsync):
                    return Task.FromResult<IReadOnlyList<MeshPins.Pin>>([.. rows.Pins.Values]);
                case nameof(IMeshStore.PinPresenceAsync):
                    return Task.FromResult(There);
                default:
                    throw new NotSupportedException(method.Name);
            }
        }

        private void Keep(string id, JsonNode answer) => rows.Answers.Add(Guid.Parse(id), asked! with { Answer = answer.ToJsonString() });
    }

    private Rows rows = new();

    [SetUp]
    public void SetUp() => rows = new();

    private static RosterMember Member(string node, string machine, string? keeper = null) =>
        new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test") { Keeper = keeper };

    private static readonly RosterBody Roster = new("mesh", 1,
        [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-box", "box"), Member("node-kept", "kept", "jordan@x.com")], []);

    /// <summary>A Gateway just started, with nothing in memory. The kept node sees the pins on Org.* repos.</summary>
    private GatewayHubStore Gateway() => new(() => Roster, "node-hub", Options, GatewayHubPins.Ops((machine, asked) => FakeStore.For(machine, asked, rows), () => Roster,
        machine => machine == "kept" ? pins => [.. pins.Where(p => p.Target.StartsWith("Org.", StringComparison.Ordinal))] : null, Options), requests: rows);

    private static MeshPins Spoke(GatewayHubStore gateway, string machine = "omni", int loseAnswers = 0, NodeOwnership? ownership = null) =>
        new(new("Server=unreachable.invalid;Connect Timeout=1", machine))
        {
            Ownership = () => ownership ?? new(true, null),
            Hub = new HubMeshStore(async (method, args, cancel) =>
            {
                var answer = await gateway.CallAsync(method, "node-" + machine, args, cancel);
                return loseAnswers-- > 0 ? throw new IOException("the link dropped") : JsonNode.Parse(answer?.ToJsonString() ?? "null");
            }, Options) { ClaimRetries = 2 },
        };

    private static JsonObject SetArgs(Guid id, string target = "Repo", string? machine = "box") =>
        new() { ["requestId"] = id.ToString(), ["target"] = target, ["machine"] = machine, ["login"] = null, ["hard"] = true, ["forMin"] = null };

    private static JsonObject ClearArgs(Guid id, string target = "Repo") => new() { ["requestId"] = id.ToString(), ["target"] = target };

    private static string Refusal(GatewayHubStore gateway, string method, string node, JsonObject args) =>
        Assert.ThrowsAsync<MeshStoreException>(() => gateway.CallAsync(method, node, args, default))!.Reason;

    [Test]
    public void A_spoke_pins_another_machine_and_reads_and_clears_it()
    {
        var pins = Spoke(Gateway());
        var pin = pins.Set("m.orch-t1", "box", "ryan@x.com", hard: false, forMinutes: 30);
        Assert.That(pin, Is.EqualTo(new MeshPins.Pin(MeshPins.TicketKind, "M.ORCH-T1", "box", "ryan@x.com", "omni", At, false, At.AddMinutes(30))));
        Assert.That(pins.All(), Is.EqualTo(new[] { pin }));
        Assert.That(pins.Clear("M.ORCH-T1"), Is.True);
        Assert.That(pins.Clear("M.ORCH-T1"), Is.False);
        Assert.That(pins.All(), Is.Empty);
    }

    [Test]
    public void Who_is_there_compares_as_it_does_from_sql()
    {
        var there = Spoke(Gateway()).Present();
        Assert.That(there.Machines.Contains("OMNI"));
        Assert.That(there.SignedIn, Is.EquivalentTo(There.SignedIn));
    }

    [Test]
    public void A_lost_answer_is_asked_for_again_and_done_once()
    {
        Assert.That(Spoke(Gateway(), loseAnswers: 2).Set("Repo", "box", null).Machine, Is.EqualTo("box"));
        Assert.That(Spoke(Gateway(), loseAnswers: 2).Clear("Repo"), Is.True, "the first clear's answer, not a second one's");
        Assert.That(rows.Answers, Has.Count.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task A_retried_clear_leaves_a_newer_set_and_a_retried_set_stays_cleared(bool restarted)
    {
        var gateway = Gateway();
        GatewayHubStore Now() => restarted ? Gateway() : gateway;
        var (set, clear, newer) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await gateway.CallAsync(HubMeshStore.PinsSet, "node-omni", SetArgs(set), default);
        await gateway.CallAsync(HubMeshStore.PinsClear, "node-omni", ClearArgs(clear), default);
        await Now().CallAsync(HubMeshStore.PinsSet, "node-omni", SetArgs(set), default);
        Assert.That(rows.Pins, Is.Empty, "the retried set doesn't bring the pin back");

        await gateway.CallAsync(HubMeshStore.PinsSet, "node-box", SetArgs(newer, machine: "omni"), default);
        await Now().CallAsync(HubMeshStore.PinsClear, "node-omni", ClearArgs(clear), default);
        Assert.That(rows.Pins["Repo"].Machine, Is.EqualTo("omni"), "the retried clear leaves the other machine's newer pin");
    }

    [Test]
    public async Task A_request_id_with_another_target_is_a_conflict()
    {
        var id = Guid.NewGuid();
        var gateway = Gateway();
        await gateway.CallAsync(HubMeshStore.PinsSet, "node-omni", SetArgs(id), default);
        Assert.That(Refusal(gateway, HubMeshStore.PinsSet, "node-omni", SetArgs(id, "Other")), Is.EqualTo(MeshStoreException.Conflict));
        Assert.That(Refusal(gateway, HubMeshStore.PinsSet, "node-box", SetArgs(id)), Is.EqualTo(MeshStoreException.Conflict));
    }

    [Test]
    public void A_pin_to_nobody_is_refused()
    {
        Assert.That(Refusal(Gateway(), HubMeshStore.PinsSet, "node-omni", SetArgs(Guid.NewGuid(), machine: null)), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows.Pins, Is.Empty);
    }

    [Test]
    public void A_kept_node_changes_no_pin_not_even_its_orgs()
    {
        rows.Pins["Org.One"] = new(MeshPins.RepoKind, "Org.One", "omni", null, "omni", At);
        Assert.That(Refusal(Gateway(), HubMeshStore.PinsSet, "node-kept", SetArgs(Guid.NewGuid(), "Org.One", "kept")), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(Refusal(Gateway(), HubMeshStore.PinsClear, "node-kept", ClearArgs(Guid.NewGuid(), "Org.One")), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows.Pins["Org.One"].Machine, Is.EqualTo("omni"));
        foreach (var here in new NodeOwnership[] { new(true, "jordan@x.com"), new(false, null) })
            Assert.That(Assert.Throws<MeshStoreException>(() => Spoke(Gateway(), "omni", ownership: here).Clear("Org.One"))!.Reason, Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows.Pins, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_kept_node_reads_its_orgs_pins_and_nothing_of_the_others()
    {
        rows.Pins["Org.One"] = new(MeshPins.RepoKind, "Org.One", null, "ryan@x.com", "omni", At);
        rows.Pins["Secret"] = new(MeshPins.RepoKind, "Secret", "snowcrash", "amy@x.com", "omni", At);
        var kept = Spoke(Gateway(), "kept");
        Assert.That(kept.All().Single().Target, Is.EqualTo("Org.One"));
        var there = kept.Present();
        Assert.That(there.Machines, Is.EquivalentTo(new[] { "omni" }));
        Assert.That(there.SignedIn, Is.EquivalentTo(new[] { MeshLogins.Grid.Key("omni", "ryan@x.com") }));
        Assert.That(MeshPins.Available(kept.All()[0], there));
    }

    [Test]
    public void The_mapping_and_the_tickets_repo_say_which_pins_a_kept_node_sees()
    {
        var root = Path.Combine(Path.GetTempPath(), "hub-pins-" + Guid.NewGuid().ToString("N"));
        try
        {
            var repos = new[] { "A", "B" }.Select(code =>
            {
                var dir = Path.Combine(root, code);
                Directory.CreateDirectory(Path.Combine(dir, ".git"));
                Directory.CreateDirectory(Path.Combine(dir, "docs"));
                File.WriteAllText(Path.Combine(dir, "docs", "USER_STORIES.md"),
                    $"---\ncode: {code}\n---\n\n# {code}\n\n## Tickets\n\n| ID | Date | Type | Status | Summary | Ref |\n|---|---|---|---|---|---|\n| {code}-T1 | 2026-10-01 | fix | open | one | — |\n");
                return new Repo(code, dir);
            }).ToList();
            TicketsDb Open() => TicketsDb.OpenFile(Path.Combine(root, "Tickets.db"));
            using (var db = Open()) db.Import(repos);

            var orgs = new OrgDirectory([new Organization("sales", "Sales")], [new OrgMember("sales", "Jordan", "jordan@x.com")]);
            var settings = new OrchestratorSettings { RepoOrgs = new() { ["a"] = "sales", ["B"] = "gone" } };
            MeshPins.Pin On(string target) => new(MeshPins.TargetOf(target).Kind, target, "omni", null, "omni", At);
            MeshPins.Pin[] all = [On("A"), On("B"), On("Unmapped"), On("A-T1"), On("B-T1"), On("A-T9")];
            var seen = GatewayHubPins.ByRoster(() => Roster, () => orgs, () => settings, Open);
            Assert.That(seen("kept")!(all).Select(p => p.Target), Is.EqualTo(new[] { "A", "A-T1" }));

            string Fails(Func<OrgDirectory> given, Func<TicketsDb?> tickets) => Assert.Throws<MeshStoreException>(() =>
                GatewayHubPins.ByRoster(() => Roster, given, () => settings, tickets)("kept")!([]))!.Reason;
            Assert.That(Fails(() => new([new Organization("sales", "Sales")], []), Open), Is.EqualTo(MeshStoreException.Refused), "a keeper in no org");
            Assert.That(Fails(() => orgs, () => null), Is.EqualTo(MeshStoreException.Unavailable), "said even with no pin to leave out");
            Assert.That(Fails(() => throw new IOException(), Open), Is.EqualTo(MeshStoreException.Unavailable));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Test]
    public void When_the_orgs_cant_be_read_a_kept_node_is_told_nothing()
    {
        var seen = GatewayHubPins.ByRoster(() => Roster, null, () => new OrchestratorSettings(), () => null);
        Assert.That(seen("omni"), Is.Null, "the owner's own node sees every pin");
        Assert.That(Assert.Throws<MeshStoreException>(() => seen("kept"))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Assert.Throws<MeshStoreException>(() => seen("stranger"))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(Assert.Throws<MeshStoreException>(() => GatewayHubPins.ByRoster(null, null, null, () => null)("omni"))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }

    [Test]
    public void A_hub_that_cant_answer_pins_nothing_away_and_never_tries_sql()
    {
        var settings = new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub };
        var omni = new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "omni");
        Assert.Throws<InvalidOperationException>(() => MeshPins.For(settings, omni)!.All());
        Assert.That(MeshPins.ElsewhereFor(settings, "ryan@x.com", omni), Is.Null);
        Assert.That(MeshPins.PinOf(settings, "M.ORCH-T1", "Repo", omni), Is.Null);
        Assert.That(MeshPins.For(new OrchestratorSettings(), omni)!.Hub, Is.Null, "sql by default");
    }
}
