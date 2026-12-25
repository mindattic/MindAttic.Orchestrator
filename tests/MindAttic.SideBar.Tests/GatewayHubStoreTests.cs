using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5166 (docs/contracts/HUB_STORE.md): the hub knows a caller by its link's NodeId, refuses a revoked one, another
/// node's rows and what passes the caps, runs a request id once, and leaves one line per write.</summary>
public sealed class GatewayHubStoreTests
{
    private const string Write = "store.test.write", Read = "store.test.read";
    private static readonly MeshHubOptions Hub = MeshHubOptions.Default with { HubMachine = "SnowCrash", MaxRequestKb = 16, MaxBatchRows = 2, RequestKeepMinutes = 10 };

    private readonly List<string> log = [];
    private readonly List<string> ran = [];
    private DateTimeOffset now;
    private Func<Task>? during;

    [SetUp]
    public void SetUp()
    {
        log.Clear();
        ran.Clear();
        now = DateTimeOffset.UtcNow;
        during = null;
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static readonly RosterBody Roster = new("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-third", "third")], []);

    private GatewayHubStore Store(RosterBody? roster = null, string self = "node-hub") => new(() => roster ?? Roster, self, Hub, new Dictionary<string, HubStoreOp>
    {
        [Write] = new(true, async (machine, _) =>
        {
            ran.Add(machine);
            if (during is { } wait) await wait();
            return (new JsonObject { ["run"] = ran.Count }, 1);
        }),
        [Read] = new(false, (machine, _) => { ran.Add(machine); return Task.FromResult<(JsonNode?, int)>((new JsonArray(), 0)); }),
    }, log.Add, () => now);

    private static JsonObject Args(Guid id) => new() { ["requestId"] = id.ToString() };

    private static string Refusal(GatewayHubStore store, string node, JsonObject args, string method = Write) =>
        Assert.ThrowsAsync<MeshStoreException>(() => store.Methods[method](node, args, default))!.Reason;

    [Test]
    public async Task A_write_runs_as_the_links_machine_and_leaves_one_line_without_values()
    {
        var args = Args(Guid.NewGuid());
        args["version"] = "secret-value";
        await Store().Methods[Write]("node-omni", args, default);

        Assert.That(ran, Is.EqualTo(new[] { "omni" }));
        Assert.That(log, Has.Count.EqualTo(1));
        Assert.That(log[0], Does.Contain(Write).And.Contain("omni").And.Contain("1 rows, ok").And.Not.Contain("secret-value"));
    }

    [Test]
    public void Another_nodes_row_is_refused()
    {
        var args = Args(Guid.NewGuid());
        args["machine"] = "third";
        Assert.That(Refusal(Store(), "node-omni", args), Is.EqualTo(MeshStoreException.Refused));
        Assert.That(ran, Is.Empty);
        Assert.That(log.Single(), Does.EndWith("0 rows, refused"));
    }

    [Test]
    public async Task A_write_with_a_row_naming_another_machine_is_refused()
    {
        foreach (var other in new JsonNode[] { "third", 7 })
        {
            var args = Args(Guid.NewGuid());
            args["rows"] = new JsonArray(new JsonObject { ["machine"] = "OMNI" }, new JsonObject { ["machine"] = other });
            Assert.That(Refusal(Store(), "node-omni", args), Is.EqualTo(MeshStoreException.Refused));
        }
        Assert.That(ran, Is.Empty);
        Assert.That(log, Has.Count.EqualTo(2).And.All.EndsWith("0 rows, refused"));

        var own = Args(Guid.NewGuid());
        own["rows"] = new JsonArray(new JsonObject { ["machine"] = "OMNI" }, new JsonObject());
        await Store().Methods[Write]("node-omni", own, default);
        Assert.That(ran, Is.EqualTo(new[] { "omni" }));
    }

    [Test]
    public void A_revoked_rotated_out_or_unknown_node_is_refused()
    {
        var revoked = Roster with { Revoked = [new RosterRevocation("node-omni", "lost", now.AddMinutes(-1), "test")] };
        var rotated = Roster with { Members = [Roster.Members[0], Roster.Members[1] with { RotatedTo = "node-new", RotatedUntil = now.AddMinutes(-1) }] };
        foreach (var (roster, node) in new[] { (revoked, "node-omni"), (rotated, "node-omni"), (Roster, "node-stranger") })
        {
            Assert.That(Refusal(Store(roster), node, Args(Guid.NewGuid())), Is.EqualTo(MeshStoreException.Refused));
            Assert.That(Refusal(Store(roster), node, [], Read), Is.EqualTo(MeshStoreException.Refused));
        }
        Assert.That(ran, Is.Empty);
    }

    [Test]
    public void A_node_that_isnt_the_hub_refuses() =>
        Assert.That(Refusal(Store(self: "node-third"), "node-omni", [], Read), Is.EqualTo(MeshStoreException.Refused));

    [Test]
    public async Task A_repeated_request_id_runs_once()
    {
        var store = Store();
        var id = Guid.NewGuid();
        var first = await store.Methods[Write]("node-omni", Args(id), default);
        var again = await store.Methods[Write]("node-omni", Args(id), default);

        Assert.That(ran, Has.Count.EqualTo(1));
        Assert.That(again!.ToJsonString(), Is.EqualTo(first!.ToJsonString()));
        Assert.That(Refusal(store, "node-third", Args(id)), Is.EqualTo(MeshStoreException.Conflict));

        now = now.AddMinutes(11);
        await store.Methods[Write]("node-omni", Args(id), default);
        Assert.That(ran, Has.Count.EqualTo(2), "forgotten after the keep time");
    }

    [Test]
    public async Task A_repeat_while_the_first_runs_joins_it_and_a_failed_one_runs_again()
    {
        var store = Store();
        var id = Guid.NewGuid();
        var gate = new TaskCompletionSource();
        during = () => gate.Task;
        var first = store.Methods[Write]("node-omni", Args(id), default);
        var second = store.Methods[Write]("node-omni", Args(id), default);
        gate.SetException(new TimeoutException());

        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => first)!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
        Assert.ThrowsAsync<MeshStoreException>(() => second);
        Assert.That(ran, Has.Count.EqualTo(1));
        during = null;
        await store.Methods[Write]("node-omni", Args(id), default);
        Assert.That(ran, Has.Count.EqualTo(2));
    }

    [Test]
    public void The_caps_refuse_before_anything_runs()
    {
        var big = Args(Guid.NewGuid());
        big["version"] = new string('x', 17 * 1024);
        Assert.That(Refusal(Store(), "node-omni", big), Is.EqualTo(MeshStoreException.TooLarge));
        var batch = Args(Guid.NewGuid());
        batch["rows"] = new JsonArray(1, 2, 3);
        Assert.That(Refusal(Store(), "node-omni", batch), Is.EqualTo(MeshStoreException.TooLarge));
        Assert.That(ran, Is.Empty);
    }

    [Test]
    public void A_write_needs_a_request_id() =>
        Assert.That(Refusal(Store(), "node-omni", new JsonObject { ["requestId"] = "x\nforged line" }), Is.EqualTo(MeshStoreException.Refused));

    [Test]
    public void The_sql_store_serves_the_members_read_the_heartbeat_the_activity_the_ui_rows_the_organization_tables_the_databases_the_node_rows_the_mail_the_pins_the_pushes_the_claims_and_the_tickets() =>
        Assert.That(GatewayHubStore.Sql(Hub).Keys, Is.EquivalentTo(new[] { HubMeshStore.MembersRead, HubMeshStore.Heartbeat, GatewayHubActivity.Append,
            HubMeshStore.SchemaRead, HubMeshStore.UiFlush, HubMeshStore.UiSince, HubMeshStore.OrgSnapshot, HubMeshStore.OrgWrite, HubMeshStore.DatabasesRead, HubMeshStore.DatabasesUpsert,
            HubMeshStore.AccountsPublish, HubMeshStore.AccountsRead, HubMeshStore.BuildsReport, HubMeshStore.BuildsRead, HubMeshStore.BurnPublishAndRead, HubMeshStore.BurnRead,
            HubMeshStore.LoginsPublish, HubMeshStore.LoginsUsage, HubMeshStore.LoginsRead, HubMeshStore.AgentsPublish, HubMeshStore.AgentsRead,
            HubMeshStore.ResourcesPublish, HubMeshStore.ResourcesRead, HubMeshStore.StatsPublish, HubMeshStore.StatsRead,
            HubMeshStore.MailSend, HubMeshStore.MailUndelivered, HubMeshStore.MailFind, HubMeshStore.MailDelivered, HubMeshStore.MailRead,
            HubMeshStore.PinsSet, HubMeshStore.PinsClear, HubMeshStore.PinsRead, HubMeshStore.PushesRecord, HubMeshStore.PushesLatest,
            HubMeshStore.Claim, HubMeshStore.Renew, HubMeshStore.Release, HubMeshStore.MayClose, HubMeshStore.CloseRefusal, HubMeshStore.ClaimsRead, HubMeshStore.Recovered,
            GatewayHubTickets.List, GatewayHubTickets.Show, GatewayHubTickets.Queue, GatewayHubTickets.New, GatewayHubTickets.Note, GatewayHubTickets.Link,
            GatewayHubTickets.Level, GatewayHubTickets.Priority, GatewayHubTickets.Label, GatewayHubTickets.Describe, GatewayHubTickets.Changes }));
}
