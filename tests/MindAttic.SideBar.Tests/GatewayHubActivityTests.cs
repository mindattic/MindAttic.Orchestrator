using System.Text.Json.Nodes;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T5174 (docs/contracts/HUB_STORE.md "Activity"): a spoke's prompt-log batch is stored as its own machine's, within the
/// caps, and its content reaches no log line or error.</summary>
public sealed class GatewayHubActivityTests
{
    private static readonly MeshHubOptions Hub = MeshHubOptions.Default with { HubMachine = "SnowCrash", MaxBatchRows = 2 };
    private static readonly RosterBody Roster = new("mesh", 1, [Member("node-hub", "snowcrash"), Member("node-omni", "omni")], []);

    private readonly List<string> log = [];
    private readonly List<(string Machine, HubActivityRow Row)> stored = [];

    [SetUp]
    public void SetUp()
    {
        log.Clear();
        stored.Clear();
    }

    private static RosterMember Member(string node, string machine) => new(node, machine, [RosterMember.Node], "", DateTimeOffset.UtcNow, "test");

    private GatewayHubStore Store() => new(() => Roster, "node-hub", Hub, new Dictionary<string, HubStoreOp>
    {
        [GatewayHubActivity.Append] = GatewayHubActivity.Op((machine, rows) =>
        {
            stored.AddRange(rows.Select(r => (machine, r)));
            return Task.FromResult(rows.Count);
        }),
    }, log.Add);

    private static JsonObject Row(string content = "private words") => new()
    {
        ["rowId"] = Guid.NewGuid().ToString(), ["receivedAtUtc"] = "2026-12-24T10:00:00.0000000Z", ["project"] = "P", ["cwd"] = "C:\\P",
        ["sessionId"] = "s", ["content"] = content,
    };

    private static JsonObject Batch(params JsonNode[] rows) => new() { ["requestId"] = Guid.NewGuid().ToString(), ["rows"] = new JsonArray(rows) };

    private MeshStoreException Refusal(JsonObject args) =>
        Assert.ThrowsAsync<MeshStoreException>(() => Store().CallAsync(GatewayHubActivity.Append, "node-omni", args, default))!;

    [Test]
    public async Task A_batch_is_stored_with_the_callers_machine_and_its_content_isnt_logged()
    {
        var answer = await Store().CallAsync(GatewayHubActivity.Append, "node-omni", Batch(Row(), Row()), default);

        Assert.That(answer!["accepted"]!.GetValue<int>(), Is.EqualTo(2));
        Assert.That(stored.Select(s => s.Machine), Is.EqualTo(new[] { "omni", "omni" }));
        Assert.That(stored[0].Row.ReceivedAtUtc, Is.EqualTo(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc)));
        Assert.That(log.Single(), Does.Contain("2 rows, ok").And.Not.Contain("private"));
    }

    [Test]
    public void An_oversize_batch_is_refused()
    {
        Assert.That(Refusal(Batch(Row(), Row(), Row())).Reason, Is.EqualTo(MeshStoreException.TooLarge));
        Assert.That(Refusal(Batch(Row(new string('x', Hub.MaxRequestKb * 1024)))).Reason, Is.EqualTo(MeshStoreException.TooLarge));
        Assert.That(stored, Is.Empty);
    }

    [Test]
    public void Another_machines_row_or_one_that_cant_be_stored_refuses_the_batch_by_its_place()
    {
        var other = Row();
        other["machine"] = "snowcrash";
        var noId = Row();
        noId.Remove("rowId");
        foreach (var bad in new[] { other, noId, Row(" ") })
        {
            var refusal = Refusal(Batch(Row(), bad));
            Assert.That(refusal.Reason, Is.EqualTo(MeshStoreException.Refused));
            Assert.That(refusal.Message, Does.StartWith("row 1:").And.Not.Contain("private"));
        }
        Assert.That(stored, Is.Empty);
    }

    [Test]
    public async Task The_route_forwards_a_spokes_batch_over_the_link_and_runs_the_hubs_own_directly()
    {
        var sent = new List<string>();
        Task<JsonNode?> Link(string method, JsonNode? args, CancellationToken cancel)
        {
            sent.Add(method);
            return Task.FromResult<JsonNode?>(new JsonObject());
        }

        await GatewayHubActivity.For(Store(), "node-omni", () => Roster, Link, Hub)(Batch(Row()), default);
        Assert.That(sent, Is.EqualTo(new[] { GatewayHubActivity.Append }));
        Assert.That(stored, Is.Empty);

        await GatewayHubActivity.For(Store(), "node-hub", () => Roster, Link, Hub)(Batch(Row()), default);
        Assert.That(sent, Has.Count.EqualTo(1));
        Assert.That(stored.Single().Machine, Is.EqualTo("snowcrash"));
    }
}
