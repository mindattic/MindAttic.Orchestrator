using System.Text.Json;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Setup;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3042: mesh compare's diff of a running dashboard's own replica against its node's catch-up, and the dashboard's
/// answer that carries it.</summary>
public sealed class MeshCompareLiveTests
{
    private static MeshUiState.Row Row(string key, string? value, long rev, bool deleted = false) =>
        new("mesh", key, value, deleted, rev, Guid.NewGuid(), "SNOWCRASH", null, new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));

    private static UiDump Dump(long epoch, params MeshUiState.Row[] rows) => new("mesh", epoch, rows.Length == 0 ? 0 : rows.Max(r => r.Rev), rows);

    [Test]
    public void A_dashboard_that_missed_a_row_shows_as_a_difference()
    {
        var a = Row("tab/a/name", "\"A\"", 1);
        var store = Dump(1, a, Row("tab/b/name", "\"B\"", 2));
        var live = Dump(1, a);

        var diff = MeshCompare.DiffLive(store, live);

        Assert.That(diff.Select(d => (d.Key, string.Join(",", d.Fields))), Is.EqualTo(new[] { ("tab/b/name", "missing on peer") }));
    }

    [Test]
    public void A_dashboard_holding_what_the_store_holds_matches()
    {
        var rows = new[] { Row("tab/a/name", "\"A\"", 1), Row("banner/x", null, 2, deleted: true) };

        Assert.That(MeshCompare.DiffLive(Dump(3, rows), Dump(3, rows)), Is.Empty);
    }

    [Test]
    public void Another_epoch_and_a_stale_row_are_both_named()
    {
        var diff = MeshCompare.DiffLive(Dump(2, Row("tab/a/name", "\"new\"", 5)), Dump(1, Row("tab/a/name", "\"old\"", 3)));

        Assert.That(diff.Select(d => d.Key), Is.EqualTo(new[] { MeshCompare.EpochKey, "tab/a/name" }));
        Assert.That(diff[0].Fields, Is.EqualTo(new[] { "epoch" }));
        Assert.That(diff[1].Fields, Is.EqualTo(new[] { "value", "rev" }));
    }

    [Test]
    public void An_edit_still_pending_is_named_beside_the_row_that_stands()
    {
        var standing = Row("tab/a/name", "\"A\"", 4);
        var op = new MeshUiReplica.Op(Guid.NewGuid(), "tab/a/name", "\"mine\"", false, 4, DateTime.UtcNow, 2, DateTime.UtcNow);
        var live = Dump(1, standing) with { Outbox = [op] };

        var diff = MeshCompare.DiffLive(Dump(1, standing), live);

        Assert.That(diff, Has.Count.EqualTo(1));
        Assert.That((diff[0].Key, diff[0].Fields.Single()), Is.EqualTo(("tab/a/name", "pending")));
        Assert.That(diff[0].Here, Is.EqualTo(standing));
        Assert.That((diff[0].Peer!.Value, diff[0].Peer!.Rev), Is.EqualTo(((string?)"\"mine\"", 4L)));
    }

    [Test]
    public void A_replicas_dump_holds_the_applied_rows_and_its_outbox_apart()
    {
        var replica = new MeshUiReplica(null);
        replica.Apply(new MeshUiState.Batch(1, 0, 2, [Row("banner/a", "\"one\"", 1), Row("banner/b", "\"two\"", 2)]));
        replica.Edit("banner/a", "\"edited\"");

        var dump = replica.Dump();

        Assert.That((dump.Epoch, dump.Watermark), Is.EqualTo((1L, 2L)));
        Assert.That(dump.Rows.Select(r => (r.Key, r.Value)), Is.EqualTo(new[] { ("banner/a", (string?)"\"one\""), ("banner/b", (string?)"\"two\"") }));
        Assert.That(dump.Outbox!.Select(o => (o.Key, o.Value)), Is.EqualTo(new[] { ("banner/a", (string?)"\"edited\"") }));
    }

    [Test]
    public void A_dump_printed_as_mesh_replica_prints_it_is_read_back_with_its_outbox()
    {
        var op = new MeshUiReplica.Op(Guid.NewGuid(), "banner/a", "\"x\"", false, 3, new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc), 1, DateTime.UtcNow);
        var text = JsonSerializer.Serialize(Dump(2, Row("banner/a", "\"y\"", 3)) with { Outbox = [op] },
            new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var dump = MeshCompare.ParseDump(text);

        Assert.That(dump, Is.Not.Null);
        Assert.That(dump!.Outbox!.Single(), Is.EqualTo(op));
        Assert.That(dump.Rows.Single().Key, Is.EqualTo("banner/a"));
    }

    [Test]
    public void The_dashboards_report_is_written_and_read_back()
    {
        var dir = Path.Combine(Path.GetTempPath(), "MindAttic.Tests", "replica-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.That(DashboardReplica.Write(new("nonce12345", Dump(1, Row("banner/a", "\"y\"", 1)), null), dir), Is.True);
            Assert.That(DashboardReplica.Write(new("nonce67890", null, "reading it failed"), dir), Is.True);

            var report = DashboardReplica.Read("nonce12345", dir);
            Assert.That(report!.Dump!.Rows.Single().Value, Is.EqualTo("\"y\""));
            Assert.That(DashboardReplica.Read("nonce67890", dir)!.Error, Is.EqualTo("reading it failed"));
            Assert.That(DashboardReplica.Read("absent0000", dir), Is.Null);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Test]
    public void The_replica_request_is_read_from_the_handed_arguments()
    {
        Assert.That(DashboardRequest.ReplicaNonce(["--ui-replica", "abcdef123456"]), Is.EqualTo("abcdef123456"));
        Assert.That(DashboardRequest.ReplicaNonce(["--ui-replica", "--show"]), Is.Null);
        Assert.That(DashboardRequest.ReplicaNonce(["--capture", "abcdef123456"]), Is.Null);
    }
}
