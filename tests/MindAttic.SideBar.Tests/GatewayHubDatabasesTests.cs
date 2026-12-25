using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5645: a spoke's database registry is the hub's, through its Gateway, with no SQL on the spoke.</summary>
public sealed class GatewayHubDatabasesTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash" };

    private sealed class FakeStore(string machine, List<MeshDatabases.Row> rows, bool behind) : IMeshStore
    {
        public IMeshClaimStore Claims => throw new NotSupportedException();
        public Task<MeshOrgSnapshot> OrgSnapshotAsync(CancellationToken cancel = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<MeshDatabases.Row>> DatabasesAsync(bool requireSchema = false, CancellationToken cancel = default) =>
            behind && requireSchema ? throw new MeshSchemaException("the owner step") : Task.FromResult<IReadOnlyList<MeshDatabases.Row>>(behind ? [] : [.. rows]);

        public Task DatabaseUpsertAsync(string requestId, string name, string databaseName, string kind, string? hostMachine = null, CancellationToken cancel = default)
        {
            rows.Add(new(name, hostMachine ?? machine, databaseName, kind, machine, DateTime.UtcNow));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<MeshMembers.Member>> MembersAsync(string? machine = null, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task HeartbeatAsync(string requestId, string? version, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<int> SchemaVersionAsync(CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MeshUiState.Result>> UiFlushAsync(string requestId, IReadOnlyList<MeshUiState.Edit> edits, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<MeshUiState.Batch> UiSinceAsync(long epoch, long rev, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<long> UiEpochAsync(CancellationToken cancel = default) => throw new NotSupportedException();
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static GatewayHubStore Gateway(List<MeshDatabases.Row> rows, bool behind = false) =>
        new(() => new RosterBody("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni")], []), "node-hub", Options,
            GatewayHubDatabases.Ops(machine => new FakeStore(machine, rows, behind)));

    private static MeshDatabases Spoke(GatewayHubStore gateway) => new(new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "omni"))
    {
        Hub = new HubMeshStore(async (method, args, cancel) => JsonNode.Parse((await gateway.CallAsync(method, "node-omni", args, cancel))?.ToJsonString() ?? "null"), Options),
    };

    [Test]
    public void A_database_recorded_on_the_spoke_is_the_callers_in_the_hubs_store()
    {
        List<MeshDatabases.Row> rows = [];
        var spoke = Spoke(Gateway(rows));
        spoke.Upsert(" Prose ", "ProseDb", "sqlserver");
        spoke.Upsert("Gadfly", "Gadfly", "remote", "far-host");

        Assert.That(rows.Select(r => (r.Name, r.HostMachine, r.UpdatedBy)), Is.EqualTo(new[] { ("Prose", "omni", "omni"), ("Gadfly", "far-host", "omni") }));
        Assert.That(spoke.List(requireSchema: true), Is.EqualTo(rows));
    }

    [Test]
    public void A_hub_behind_is_a_schema_refusal_only_when_the_schema_is_required()
    {
        var spoke = Spoke(Gateway([], behind: true));
        Assert.That(spoke.List(), Is.Empty);
        Assert.That(Assert.Throws<MeshSchemaException>(() => spoke.List(requireSchema: true))!.Message, Does.Contain("the owner step"));
    }

    [Test]
    public void A_name_over_the_columns_length_is_refused()
    {
        List<MeshDatabases.Row> rows = [];
        Assert.That(Assert.Throws<MeshStoreException>(() => Spoke(Gateway(rows)).Upsert(new string('x', 129), "db", "sqlserver"))!.Reason, Is.EqualTo(MeshStoreException.Refused));
        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void For_on_a_spoke_with_no_hub_named_says_unavailable_and_never_tries_sql()
    {
        var settings = new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub };
        var databases = MeshDatabases.For(settings, new MeshConfig("Server=unreachable.invalid;Connect Timeout=1", "omni"))!;
        Assert.That(Assert.Throws<MeshStoreException>(() => databases.List())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }
}
