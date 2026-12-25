using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Settings;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5171: a spoke's shared UI rows go to the hub's store through its Gateway, with no SQL on the spoke.</summary>
public sealed class GatewayHubUiTests
{
    private static readonly MeshHubOptions Options = MeshHubOptions.Default with { Access = MeshHubOptions.Hub, HubMachine = "snowcrash", MaxRequestKb = 16, MaxBatchRows = 2 };

    /// <summary>The hub's rows in memory, in place of its SQL Server.</summary>
    private sealed class FakeStore(string machine, List<MeshUiState.Row> rows, int schema) : IMeshStore
    {
        public IMeshClaimStore Claims => throw new NotSupportedException();
        public Task<MeshOrgSnapshot> OrgSnapshotAsync(CancellationToken cancel = default) => throw new NotSupportedException();

        public Task<int> SchemaVersionAsync(CancellationToken cancel = default) => Task.FromResult(schema);

        public Task<IReadOnlyList<MeshUiState.Result>> UiFlushAsync(string requestId, IReadOnlyList<MeshUiState.Edit> edits, CancellationToken cancel = default)
        {
            var results = new List<MeshUiState.Result>();
            foreach (var e in edits)
            {
                var row = new MeshUiState.Row(MeshUiState.OwnerScope, e.Key, e.Value, e.Value is null, rows.Count + 1, e.OpId, machine, e.By, DateTime.UtcNow);
                rows.Add(row);
                results.Add(new(MeshUiState.Status.Applied, row.Rev, row));
            }
            return Task.FromResult<IReadOnlyList<MeshUiState.Result>>(results);
        }

        public Task<MeshUiState.Batch> UiSinceAsync(long epoch, long rev, CancellationToken cancel = default)
        {
            var from = epoch == 3 && rev > 0 && rev <= rows.Count ? rev : 0;
            List<MeshUiState.Row> newer = [.. rows.Where(r => r.Rev > from)];
            return Task.FromResult(new MeshUiState.Batch(3, from, newer.Count > 0 ? newer[^1].Rev : from, newer));
        }

        public Task<long> UiEpochAsync(CancellationToken cancel = default) => Task.FromResult(3L);
        public Task<IReadOnlyList<MeshMembers.Member>> MembersAsync(string? machine = null, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task HeartbeatAsync(string requestId, string? version, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MeshDatabases.Row>> DatabasesAsync(bool requireSchema = false, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task DatabaseUpsertAsync(string requestId, string name, string databaseName, string kind, string? hostMachine = null, CancellationToken cancel = default) => throw new NotSupportedException();
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private static GatewayHubStore Gateway(List<MeshUiState.Row> rows, int schema = MeshSchema.Version, List<string>? log = null) =>
        new(() => new RosterBody("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni")], []), "node-hub", Options,
            GatewayHubUi.Ops(machine => new FakeStore(machine, rows, schema), Options), (log ?? []).Add);

    /// <summary>A spoke's state, whose own connection could never open.</summary>
    private static MeshUiState Spoke(GatewayHubStore gateway) =>
        new(new MeshConfig("Server=unreachable.invalid;Connect Timeout=1;Application Name=" + Guid.NewGuid().ToString("N"), "omni"))
        {
            Hub = new HubMeshStore(async (method, args, cancel) => JsonNode.Parse((await gateway.CallAsync(method, "node-omni", args, cancel))?.ToJsonString() ?? "null"), Options),
        };

    [Test]
    public void A_ui_row_edited_on_the_spoke_reaches_the_hubs_store()
    {
        List<MeshUiState.Row> rows = [];
        List<string> log = [];
        var replica = new MeshUiReplica(null);
        var key = MeshUiKeys.PresenceKey("omni");
        var sync = new SqlReplicaSync(replica, Spoke(Gateway(rows, log: log)), new OrchestratorSettings(), "ryan");
        replica.Edit(key, "\"secret-value\"");

        Assert.That(sync.Flush(), Is.EqualTo(1));
        Assert.That(rows.Single(), Has.Property("Key").EqualTo(key).And.Property("Value").EqualTo("\"secret-value\"")
            .And.Property("SetBy").EqualTo("omni").And.Property("SetByUser").EqualTo("ryan"));
        Assert.That(replica.Outbox, Is.Empty);
        Assert.That(log.Single(), Does.Contain("1 rows, ok").And.Not.Contain("secret-value"));
    }

    [Test]
    public void A_long_read_comes_in_pages_and_is_one_batch()
    {
        List<MeshUiState.Row> rows = [];
        var spoke = Spoke(Gateway(rows));
        for (var i = 0; i < 5; i++) spoke.Set(MeshUiKeys.PresenceKey("m" + i), "\"" + new string('x', 9000) + "\"", Guid.NewGuid());

        var all = spoke.Snapshot();
        Assert.That((all.Epoch, all.From, all.To, all.Rows.Count), Is.EqualTo((3L, 0L, 5L, 5)));
        var newer = spoke.Since(3, 2);
        Assert.That((newer.From, newer.To, newer.Rows.Count), Is.EqualTo((2L, 5L, 3)));
        Assert.That(spoke.Epoch(), Is.EqualTo(3));
    }

    [Test]
    public void A_hub_behind_is_refused_with_the_owner_step()
    {
        List<MeshUiState.Row> rows = [];
        var refusal = Assert.Throws<MeshSchemaException>(() => Spoke(Gateway(rows, MeshUiState.SchemaVersion - 1)).Set(MeshUiKeys.PresenceKey("omni"), "1", Guid.NewGuid()));
        Assert.That(refusal!.Message, Does.Contain(MeshSchema.UpdateNotice));
        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void An_edit_naming_another_machine_or_no_shared_key_is_refused_and_nothing_is_written()
    {
        List<MeshUiState.Row> rows = [];
        var good = new MeshUiState.Edit(MeshUiKeys.PresenceKey("omni"), "1", MeshUiState.Edit.Lww, null, Guid.NewGuid(), null);
        var foreign = JsonSerializer.SerializeToNode(good, MeshUiPage.Json)!.AsObject();
        foreign["machine"] = "snowcrash";
        foreach (var bad in new JsonNode[] { foreign, JsonSerializer.SerializeToNode(good with { Key = "no-such-key" }, MeshUiPage.Json)! })
        {
            var args = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["rows"] = new JsonArray(JsonSerializer.SerializeToNode(good, MeshUiPage.Json), bad) };
            Assert.That(Assert.ThrowsAsync<MeshStoreException>(() => Gateway(rows).CallAsync(HubMeshStore.UiFlush, "node-omni", args, default))!.Reason,
                Is.EqualTo(MeshStoreException.Refused));
        }
        Assert.That(rows, Is.Empty);
    }

    [Test]
    public void A_spoke_with_no_link_says_unavailable_and_never_tries_sql()
    {
        var settings = new OrchestratorSettings { MeshStoreAccess = MeshHubOptions.Hub, MeshHubMachine = "snowcrash" };
        var state = MeshUiState.For(settings, new MeshConfig("Server=unreachable.invalid;Connect Timeout=1;Application Name=no-link", "omni"))!;
        Assert.That(Assert.Throws<MeshStoreException>(() => state.Snapshot())!.Reason, Is.EqualTo(MeshStoreException.Unavailable));
    }
}
