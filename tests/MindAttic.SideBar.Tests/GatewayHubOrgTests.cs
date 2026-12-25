using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5650, M.ORCH-T5651: a spoke reads the organization tables from the hub's Gateway, and the owner's own nodes write them there.</summary>
public sealed class GatewayHubOrgTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash", MaxRequestKb = 4 };

    private sealed class FakeStore(MeshOrgSnapshot snapshot) : IMeshStore
    {
        public IMeshClaimStore Claims => throw new NotSupportedException();
        public Task<MeshOrgSnapshot> OrgSnapshotAsync(CancellationToken cancel = default) => Task.FromResult(snapshot);
        public Task<int> SchemaVersionAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MeshUiState.Result>> UiFlushAsync(string requestId, IReadOnlyList<MeshUiState.Edit> rows, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<MeshUiState.Batch> UiSinceAsync(long epoch, long rev, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<long> UiEpochAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MeshMembers.Member>> MembersAsync(string? machine = null, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task HeartbeatAsync(string requestId, string? version, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MeshDatabases.Row>> DatabasesAsync(bool requireSchema = false, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task DatabaseUpsertAsync(string requestId, string name, string databaseName, string kind, string? hostMachine = null, CancellationToken cancel = default) => throw new NotSupportedException();
    }

    private static MeshOrgSnapshot Snapshot(string name = "Ann", bool agents = true) => new(agents ? MeshSchema.Version : MeshOrgTables.AgentsVersion - 1,
        [new JsonObject { ["email"] = "ann@example.com", ["name"] = name, ["joined_at"] = 1750000000.5, ["alias"] = null }],
        [new JsonObject { ["id"] = "default", ["name"] = "Home", ["position"] = 0L }], [],
        agents ? [new JsonObject { ["id"] = "agt-0123456789abcdef" }] : null, [new JsonObject { ["machine"] = "snowcrash" }]);

    private static HubMeshStore Spoke(MeshOrgSnapshot snapshot)
    {
        static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");
        var gateway = new GatewayHubStore(() => new RosterBody("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni")], []), "node-hub", Options,
            GatewayHubOrg.Ops(_ => new FakeStore(snapshot), Options));
        return new(async (method, args, cancel) => JsonNode.Parse((await gateway.CallAsync(method, "node-omni", args, cancel))?.ToJsonString() ?? "null"), Options);
    }

    [Test]
    public async Task Every_table_reaches_the_spoke_as_the_hub_has_it()
    {
        var read = await Spoke(Snapshot()).OrgSnapshotAsync();
        Assert.That(read.Members.Single().ToJsonString(), Is.EqualTo(Snapshot().Members.Single().ToJsonString()));
        Assert.That(read.Organizations.Single()["name"]!.GetValue<string>(), Is.EqualTo("Home"));
        Assert.That(read.OrgMembers, Is.Empty);
        Assert.That(read.Agents!.Single()["id"]!.GetValue<string>(), Is.EqualTo("agt-0123456789abcdef"));
        Assert.That(read.MeshMembers.Single()["machine"]!.GetValue<string>(), Is.EqualTo("snowcrash"));
    }

    [Test]
    public async Task A_hub_whose_schema_has_no_agents_says_so() =>
        Assert.That((await Spoke(Snapshot(agents: false)).OrgSnapshotAsync()).Agents, Is.Null);

    [Test]
    public void An_answer_over_the_cap_is_refused_whole() =>
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => Spoke(Snapshot(new string('x', 5000))).OrgSnapshotAsync())!.Reason, Is.EqualTo(MeshStoreException.TooLarge));

    private sealed class Requests : IMeshHubRequests
    {
        public Task<MeshHubAnswer?> FindAsync(Guid requestId) => Task.FromResult<MeshHubAnswer?>(null);
        public Task KeepAsync(Guid requestId, MeshHubAnswer answer) => Task.CompletedTask;
    }

    /// <summary>One <c>store.org.write</c> from omni, kept by <paramref name="keeper"/>; <paramref name="ran"/> is told what reached the write.</summary>
    private static Task<JsonNode?> Write(string? keeper, bool rosterReads, List<string> ran)
    {
        RosterMember Member(string node, string machine, string? by = null) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test", Keeper: by);
        var body = new RosterBody("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni", keeper)], []);
        var gateway = new GatewayHubStore(() => body, "node-hub", Options, GatewayHubOrg.WriteOps(() => rosterReads ? body : null,
            (machine, verb, row) => { ran.Add($"{machine} {verb} {row["email"]}"); return new(true, null); }), requests: new Requests());
        return gateway.CallAsync(HubMeshStore.OrgWrite, "node-omni", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["verb"] = MeshOrgWrites.MemberRemove,
            ["row"] = new JsonObject { ["email"] = "ann@example.com" } }, default);
    }

    [Test]
    public async Task The_owners_own_node_writes()
    {
        var ran = new List<string>();
        Assert.That((await Write(null, true, ran))!["changed"]!.GetValue<bool>(), Is.True);
        Assert.That(ran, Is.EqualTo(new[] { "omni member.remove ann@example.com" }));
    }

    [TestCase("ann@example.com", true, MeshStoreException.Refused)]
    [TestCase("", true, MeshStoreException.Refused)]
    [TestCase(null, false, MeshStoreException.Unavailable)]
    public void A_kept_node_or_one_the_roster_cant_say_never_writes(string? keeper, bool rosterReads, string reason)
    {
        var ran = new List<string>();
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => Write(keeper, rosterReads, ran))!.Reason, Is.EqualTo(reason));
        Assert.That(ran, Is.Empty);
    }

    [TestCase("member.promote", "{}")]
    [TestCase(MeshOrgWrites.MemberSet, "{\"email\":\"ann@example.com\",\"joined_at\":1}")]
    [TestCase(MeshOrgWrites.MemberAdd, "{\"email\":\"ann\",\"role\":\"member\",\"tier\":\"standard\"}")]
    [TestCase(MeshOrgWrites.OrgRemove, "{\"id\":\"default\"}")]
    [TestCase(MeshOrgWrites.OrgSet, "{\"id\":\"acme\",\"name\":\"Acme\",\"position\":\"1\"}")]
    public void A_write_that_cant_be_read_is_refused_before_any_sql(string verb, string row) =>
        Assert.That(Assert.Throws<MeshStoreException>(() => MeshOrgWrites.Run(new MeshConfig("Server=nowhere.invalid;Connect Timeout=1", "omni"), verb, (JsonObject)JsonNode.Parse(row)!, DateTime.UtcNow))!.Reason,
            Is.EqualTo(MeshStoreException.Refused));

    [Test]
    public void An_answer_missing_a_table_is_unavailable_not_an_empty_organization()
    {
        var spoke = new HubMeshStore((_, _, _) => Task.FromResult<JsonNode?>(new JsonObject { ["schema"] = MeshSchema.Version, ["members"] = new JsonArray() }), Options);
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => spoke.OrgSnapshotAsync())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }
}
