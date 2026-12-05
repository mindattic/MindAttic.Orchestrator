using MindAttic.Orchestrator.Mesh;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2959: each dashboard publishes the CLI it shows as its own <c>presence/{machine}</c> row; readers drop their own,
/// stale and non-member rows; the publisher writes on a change or renewal and clears when idle or showing nothing.</summary>
public sealed class MeshPresenceTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    private static MeshUiState.Row Row(string machine, string? value, long rev = 1) =>
        new(MeshUiState.OwnerScope, MeshUiKeys.PresenceKey(machine), value, value is null, rev, Guid.NewGuid(), machine, null, Now);

    [Test]
    public void A_value_round_trips()
    {
        var entry = MeshPresence.Parse("omni", MeshPresence.Value("omni/s1", ["omni/s1", "rig/s2", "omni/s1"], Now));
        Assert.That(entry, Is.Not.Null);
        Assert.That(entry!.Focused, Is.EqualTo("omni/s1"));
        Assert.That(entry.Open, Is.EqualTo(new[] { "omni/s1", "rig/s2" }));
        Assert.That(entry.At, Is.EqualTo(Now));
        Assert.That(MeshPresence.Parse("omni", "not json"), Is.Null);
        Assert.That(MeshPresence.Parse("omni", null), Is.Null);
    }

    [Test]
    public void Others_drops_its_own_stale_deleted_and_non_member_rows()
    {
        var rows = new[]
        {
            Row("snowcrash", MeshPresence.Value("a/1", [], Now)),
            Row("omni", MeshPresence.Value("a/1", [], Now.AddSeconds(-10))),
            Row("old", MeshPresence.Value("a/1", [], Now.AddSeconds(-61))),
            Row("gone", MeshPresence.Value("a/1", [], Now)),
            Row("closed", null),
        }.ToDictionary(r => r.Key);
        var others = MeshPresence.Others(rows, "SnowCrash", Now, 60, ["snowcrash", "omni", "old", "closed"]);
        Assert.That(others.Select(e => e.Machine), Is.EqualTo(new[] { "omni" }));
        Assert.That(MeshPresence.Others(rows, "snowcrash", Now, 60).Select(e => e.Machine), Is.EqualTo(new[] { "gone", "omni" }));
    }

    [Test]
    public void Viewers_groups_machines_by_the_cli_on_screen()
    {
        var viewers = MeshPresence.Viewers([
            new("rig", "a/1", [], Now), new("omni", "a/1", [], Now), new("lab", "b/2", [], Now), new("idle", null, ["a/1"], Now)]);
        Assert.That(viewers["a/1"], Is.EqualTo(new[] { "omni", "rig" }));
        Assert.That(viewers["b/2"], Is.EqualTo(new[] { "lab" }));
        Assert.That(viewers, Has.Count.EqualTo(2));
    }

    [Test]
    public void The_publisher_writes_on_change_renews_and_clears()
    {
        var replica = new MeshUiReplica(null);
        var publisher = new MeshPresence.Publisher(replica, "omni");
        Assert.That(publisher.Key, Is.EqualTo("presence/omni"));
        Assert.That(publisher.Publish(null, [], false, Now, 60), Is.False, "nothing shown and nothing standing: no tombstone");

        Assert.That(publisher.Publish("omni/1", ["omni/1"], false, Now, 60), Is.True);
        Assert.That(MeshPresence.Parse("omni", replica.Value(publisher.Key))!.Focused, Is.EqualTo("omni/1"));
        Assert.That(publisher.Publish("omni/1", ["omni/1"], false, Now.AddSeconds(10), 60), Is.False, "unchanged, not due");
        Assert.That(publisher.Publish("omni/1", ["omni/1"], false, Now.AddSeconds(21), 60), Is.True, "renewed past a third of the expiry");
        Assert.That(publisher.Publish("rig/2", ["omni/1", "rig/2"], false, Now.AddSeconds(22), 60), Is.True, "selection changed");

        Assert.That(publisher.Publish("rig/2", ["omni/1"], true, Now.AddSeconds(23), 60), Is.True, "idle clears");
        Assert.That(replica.Value(publisher.Key), Is.Null);
        Assert.That(publisher.Publish("rig/2", ["omni/1"], true, Now.AddSeconds(24), 60), Is.False, "already clear");

        Assert.That(publisher.Publish("rig/2", [], false, Now.AddSeconds(25), 60), Is.True, "input again shows it again");
        Assert.That(publisher.Clear(), Is.True, "closing clears");
        Assert.That(replica.Pending(publisher.Key)!.Deleted, Is.True, "the tombstone waits for the store");
    }

    [Test]
    public void Idle_is_measured_against_the_setting() =>
        Assert.Multiple(() =>
        {
            Assert.That(MeshPresence.Idle(Now.AddMinutes(-9), Now, 10), Is.False);
            Assert.That(MeshPresence.Idle(Now.AddMinutes(-10), Now, 10), Is.True);
        });
}
