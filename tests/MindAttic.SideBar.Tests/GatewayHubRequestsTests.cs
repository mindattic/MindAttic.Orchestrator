using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5597 (docs/contracts/HUB_STORE.md decision 4): a durable write's answer outlives the Gateway that gave it. Each
/// <see cref="Store"/> is a Gateway just started, with nothing in memory.</summary>
public sealed class GatewayHubRequestsTests
{
    private const string New = "store.test.new", Close = "store.test.close", Plain = "store.test.plain";
    private static readonly MeshHubOptions Hub = MeshHubOptions.Default with { HubMachine = "SnowCrash" };

    private sealed class Table : IMeshHubRequests
    {
        public readonly Dictionary<Guid, MeshHubAnswer> Rows = [];
        public Exception? FindFails, KeepFails;

        public Task<MeshHubAnswer?> FindAsync(Guid requestId) => FindFails is { } e ? throw e : Task.FromResult(Rows.GetValueOrDefault(requestId));

        public Task KeepAsync(Guid requestId, MeshHubAnswer answer)
        {
            if (KeepFails is { } e) throw e;
            Rows.Add(requestId, answer);
            return Task.CompletedTask;
        }
    }

    private Table table = new();
    private readonly List<string> log = [];
    private int ran;

    [SetUp]
    public void SetUp()
    {
        table = new();
        log.Clear();
        ran = 0;
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static readonly RosterBody Roster = new("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni"), Member("node-third", "third")], []);

    private GatewayHubStore Store()
    {
        Task<(JsonNode?, int)> Run(string machine, JsonObject args) => Task.FromResult<(JsonNode?, int)>((new JsonObject { ["run"] = ++ran }, 1));
        return new(() => Roster, "node-hub", Hub, new Dictionary<string, HubStoreOp>
        {
            [New] = new(true, Run) { Durable = true },
            [Close] = new(true, Run) { Durable = true },
            [Plain] = new(true, Run),
        }, log.Add, requests: table);
    }

    private static Task<JsonNode?> Call(GatewayHubStore store, Guid id, string op = New, string node = "node-omni") =>
        store.CallAsync(op, node, new JsonObject { ["requestId"] = id.ToString() }, default);

    private static string Refusal(GatewayHubStore store, Guid id, string op = New, string node = "node-omni") =>
        Assert.ThrowsAsync<MeshStoreException>(() => Call(store, id, op, node))!.Reason;

    [Test]
    public async Task A_retry_after_a_restart_gets_the_first_answer()
    {
        var id = Guid.NewGuid();
        var first = await Call(Store(), id);
        var again = await Call(Store(), id);

        Assert.That(ran, Is.EqualTo(1));
        Assert.That(again!.ToJsonString(), Is.EqualTo(first!.ToJsonString()));
        Assert.That(log[^1], Does.EndWith("0 rows, replayed"));
    }

    [Test]
    public async Task After_a_restart_another_node_or_op_is_a_conflict_and_the_first_still_gets_its_answer()
    {
        var id = Guid.NewGuid();
        await Call(Store(), id);
        var restarted = Store();

        Assert.That(Refusal(restarted, id, node: "node-third"), Is.EqualTo(MeshStoreException.Conflict));
        Assert.That(Refusal(restarted, id, Close), Is.EqualTo(MeshStoreException.Conflict));
        await Call(restarted, id);
        Assert.That(ran, Is.EqualTo(1));
    }

    [Test]
    public async Task Only_a_durable_op_is_kept()
    {
        await Call(Store(), Guid.NewGuid(), Plain);
        Assert.That(table.Rows, Is.Empty);
    }

    [Test]
    public void A_table_that_cant_be_read_stops_the_write_before_it_runs()
    {
        table.FindFails = new MeshSchemaException("behind");
        Assert.That(Refusal(Store(), Guid.NewGuid()), Is.EqualTo(MeshStoreException.Schema));
        table.FindFails = new TimeoutException();
        Assert.That(Refusal(Store(), Guid.NewGuid()), Is.EqualTo(MeshStoreException.Unavailable));
        Assert.That(ran, Is.Zero);
    }

    [Test]
    public async Task A_write_whose_answer_wasnt_kept_still_answers_and_isnt_run_again_by_this_gateway()
    {
        table.KeepFails = new TimeoutException();
        var store = Store();
        var id = Guid.NewGuid();
        await Call(store, id);
        await Call(store, id);
        Assert.That(ran, Is.EqualTo(1));
        Assert.That(log, Has.Some.Contains("wasn't kept"));
    }
}

/// <summary>M.ORCH-T5597: the <c>mesh_hub_requests</c> table itself, in a throwaway mesh database.</summary>
[Category("Mesh")]
public sealed class MeshHubRequestsTests
{
    private MeshConfig? config;
    private string? database;

    [OneTimeSetUp]
    public void OneTimeSetUp() => config = MeshTestDb.Create("alpha", out database!);

    [OneTimeTearDown]
    public void OneTimeTearDown() => MeshTestDb.Drop(config, database);

    private MeshHubRequests Requests => new(config!, 10);

    private void Age(Guid id, int minutes) =>
        MeshTestDb.Exec(config!, $"UPDATE dbo.mesh_hub_requests SET at = DATEADD(MINUTE, -{minutes}, SYSUTCDATETIME()) WHERE request_id = '{id}';");

    private int Rows(Guid id)
    {
        using var connection = new SqlConnection(config!.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbo.mesh_hub_requests WHERE request_id = @id;";
        command.Parameters.AddWithValue("@id", id);
        return (int)command.ExecuteScalar()!;
    }

    [Test]
    public async Task An_answer_is_found_until_its_keep_time_and_pruned_by_the_next_one_kept()
    {
        var (old, fresh, empty) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var answer = new MeshHubAnswer("node-omni", "store.tickets.new", """{"id":"M.ORCH-T1"}""");
        await Requests.KeepAsync(old, answer);
        await Requests.KeepAsync(fresh, answer);
        Assert.That(await Requests.FindAsync(old), Is.EqualTo(answer));

        Age(old, 11);
        Age(fresh, 9);
        Assert.That(await Requests.FindAsync(old), Is.Null, "past the keep time though its row is still there");
        Assert.That(Rows(old), Is.EqualTo(1));

        await Requests.KeepAsync(empty, answer with { Answer = null });
        Assert.That(Rows(old), Is.Zero);
        Assert.That(await Requests.FindAsync(fresh), Is.EqualTo(answer));
        Assert.That((await Requests.FindAsync(empty))!.Answer, Is.Null);
    }

    [Test]
    public async Task An_id_used_again_after_its_keep_time_is_kept_anew()
    {
        var id = Guid.NewGuid();
        await Requests.KeepAsync(id, new("node-omni", "store.tickets.new", "1"));
        Age(id, 11);
        await Requests.KeepAsync(id, new("node-omni", "store.tickets.new", "2"));
        Assert.That((await Requests.FindAsync(id))!.Answer, Is.EqualTo("2"));
    }
}
