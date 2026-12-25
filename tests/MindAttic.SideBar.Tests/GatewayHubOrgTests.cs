using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5650: a spoke reads the organization tables from the hub's Gateway.</summary>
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

    [Test]
    public void An_answer_missing_a_table_is_unavailable_not_an_empty_organization()
    {
        var spoke = new HubMeshStore((_, _, _) => Task.FromResult<JsonNode?>(new JsonObject { ["schema"] = MeshSchema.Version, ["members"] = new JsonArray() }), Options);
        Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => spoke.OrgSnapshotAsync())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }
}
