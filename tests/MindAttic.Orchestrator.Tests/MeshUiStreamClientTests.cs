using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3031: the UI stream client's route for each batch and the max-revision rule it applies rows by.</summary>
public sealed class MeshUiStreamClientTests
{
    private const string Key = "presence/omni";

    private static MeshUiWireRow Row(long rev, string value, string key = Key, string scope = MeshUiState.OwnerScope) =>
        new() { Scope = scope, Key = key, Value = value, Rev = rev, OpId = Guid.NewGuid(), SetBy = "omni", SetAt = DateTime.UtcNow };

    private static MeshUiStreamBatch Batch(long epoch, long from, long to, params MeshUiWireRow[] rows) =>
        new() { Epoch = epoch, From = from, To = to, Rows = rows };

    [Test]
    public void Routes_by_epoch_and_watermark()
    {
        Assert.That(MeshUiStreamClient.RouteOf(Batch(1, 0, 5), 1, 0), Is.EqualTo(MeshUiStreamClient.Route.Replace));
        Assert.That(MeshUiStreamClient.RouteOf(Batch(2, 0, 5), 1, 9), Is.EqualTo(MeshUiStreamClient.Route.Replace));
        Assert.That(MeshUiStreamClient.RouteOf(Batch(2, 3, 5), 1, 9), Is.EqualTo(MeshUiStreamClient.Route.Ignore));
        Assert.That(MeshUiStreamClient.RouteOf(Batch(0, 0, 5), 1, 9), Is.EqualTo(MeshUiStreamClient.Route.Ignore));
        Assert.That(MeshUiStreamClient.RouteOf(Batch(1, 0, 5), 1, 9), Is.EqualTo(MeshUiStreamClient.Route.Merge));
        Assert.That(MeshUiStreamClient.RouteOf(Batch(1, 9, 12), 1, 9), Is.EqualTo(MeshUiStreamClient.Route.Merge));
        Assert.That(MeshUiStreamClient.RouteOf(Batch(1, 11, 12), 1, 9), Is.EqualTo(MeshUiStreamClient.Route.Push));
    }

    [Test]
    public void A_stale_same_epoch_snapshot_never_takes_a_row_back()
    {
        var replica = new MeshUiReplica(null);
        MeshUiStreamClient.Take(replica, Batch(1, 0, 5, Row(5, "\"new\"")));
        var (route, _) = MeshUiStreamClient.Take(replica, Batch(1, 0, 3, Row(3, "\"old\"")));
        Assert.That(route, Is.EqualTo(MeshUiStreamClient.Route.Merge));
        Assert.That(replica.Value(Key), Is.EqualTo("\"new\""));
        Assert.That(replica.Watermark, Is.EqualTo(5));
    }

    [Test]
    public void A_delta_moves_the_watermark_and_a_gap_leaves_it()
    {
        var replica = new MeshUiReplica(null);
        MeshUiStreamClient.Take(replica, Batch(1, 0, 5, Row(5, "\"a\"")));
        MeshUiStreamClient.Take(replica, Batch(1, 5, 7, Row(7, "\"b\"")));
        Assert.That((replica.Value(Key), replica.Watermark), Is.EqualTo(("\"b\"", 7L)));
        var (route, changes) = MeshUiStreamClient.Take(replica, Batch(1, 9, 10, Row(10, "\"c\"")));
        Assert.That(route, Is.EqualTo(MeshUiStreamClient.Route.Push));
        Assert.That(changes, Has.Count.EqualTo(1));
        Assert.That((replica.Value(Key), replica.Watermark), Is.EqualTo(("\"c\"", 7L)));
    }

    [Test]
    public void Another_scopes_rows_are_left_out()
    {
        var replica = new MeshUiReplica(null);
        MeshUiStreamClient.Take(replica, Batch(1, 0, 5, Row(5, "\"x\"", scope: "org-2")));
        Assert.That(replica.Get(Key), Is.Null);
    }

    [Test]
    public void Streams_only_to_peers_with_a_peer_key()
    {
        var settings = new OrchestratorSettings
        {
            Gateway = new GatewaySettings
            {
                Remotes =
                [
                    new GatewayRemote { Name = "omni", Url = "https://omni:7443", SealedPeerKey = "sealed" },
                    new GatewayRemote { Name = "teammate", Url = "https://teammate:7443", SealedToken = "sealed" },
                ],
            },
        };
        Assert.That(MeshUiStreamClient.Peers(settings).Select(p => p.Name), Is.EqualTo(new[] { "omni" }));
    }
}
