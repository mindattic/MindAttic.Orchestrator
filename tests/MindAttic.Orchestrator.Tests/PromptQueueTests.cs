using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3132: a CLI's prompt queue is one <c>queue/{sessionId}/{itemId}</c> row per item in the shared UI replica, read
/// in fractional-index order; add, move, edit, cancel, mark-sending and remove each write one row, and a replica reloaded from its
/// store keeps the queue.</summary>
public sealed class PromptQueueTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private JsonStore Store() => new(Path.Combine(temps.New(), "store"));

    private static string[] Texts(MeshUiReplica replica, string session = "s1") => [.. PromptQueue.Items(replica, session).Select(p => p.Text)];

    [Test]
    public void Added_prompts_queue_in_order_per_cli()
    {
        var replica = new MeshUiReplica(null);
        var a = PromptQueue.Add(replica, "s1", "first", "rig");
        PromptQueue.Add(replica, "s1", "second", "omni");
        PromptQueue.Add(replica, "s2", "elsewhere", "rig");
        PromptQueue.Add(replica, "s1", "third", "rig");

        Assert.That(Texts(replica), Is.EqualTo(new[] { "first", "second", "third" }));
        Assert.That(Texts(replica, "s2"), Is.EqualTo(new[] { "elsewhere" }));
        Assert.That(a.State, Is.EqualTo(PromptQueue.Queued));
        Assert.That(a.By, Is.EqualTo("rig"));
        Assert.That(replica.Pending(MeshUiKeys.QueueItem("s1", a.Id)), Is.Not.Null, "an add is one pending edit of the item's row");
        Assert.That(PromptQueue.Parse(replica.Value(MeshUiKeys.QueueItem("s1", a.Id))), Is.EqualTo(a));
    }

    [Test]
    public void Move_writes_one_key_between_the_new_neighbours()
    {
        var replica = new MeshUiReplica(null);
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        var b = PromptQueue.Add(replica, "s1", "b", "rig");
        var c = PromptQueue.Add(replica, "s1", "c", "rig");

        var moved = PromptQueue.Move(replica, "s1", c.Id, 0);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "c", "a", "b" }));
        Assert.That(PromptQueue.Get(replica, "s1", a.Id)!.Order, Is.EqualTo(a.Order), "neighbours keep their keys");
        Assert.That(moved!.Id, Is.EqualTo(c.Id));

        PromptQueue.Move(replica, "s1", c.Id, 1);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "c", "b" }));
        PromptQueue.Move(replica, "s1", a.Id, 99);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "c", "b", "a" }));
        Assert.That(PromptQueue.Move(replica, "s1", "missing", 0), Is.Null);
        Assert.That(b.Order, Is.EqualTo(PromptQueue.Get(replica, "s1", b.Id)!.Order));
    }

    [Test]
    public void Edit_keeps_the_place_and_cancel_leaves_a_tombstone()
    {
        var replica = new MeshUiReplica(null);
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        var b = PromptQueue.Add(replica, "s1", "b", "rig");
        PromptQueue.Add(replica, "s1", "c", "rig");

        Assert.That(PromptQueue.Edit(replica, "s1", a.Id, "a2")!.Order, Is.EqualTo(a.Order));
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a2", "b", "c" }));

        Assert.That(PromptQueue.Cancel(replica, "s1", b.Id), Is.True);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a2", "c" }));
        Assert.That(replica.Get(MeshUiKeys.QueueItem("s1", b.Id))!.Deleted, Is.True, "a cancelled item is a tombstone");
        Assert.That(PromptQueue.Cancel(replica, "s1", b.Id), Is.False);
        Assert.That(PromptQueue.Edit(replica, "s1", b.Id, "x"), Is.Null);
    }

    [Test]
    public void A_sending_item_cannot_be_edited_or_cancelled_but_is_removed_once_delivered()
    {
        var replica = new MeshUiReplica(null);
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        PromptQueue.Add(replica, "s1", "b", "rig");

        Assert.That(PromptQueue.MarkSending(replica, "s1", a.Id)!.IsSending, Is.True);
        Assert.That(PromptQueue.Items(replica, "s1")[0].State, Is.EqualTo(PromptQueue.Sending));
        Assert.That(PromptQueue.Edit(replica, "s1", a.Id, "late"), Is.Null);
        Assert.That(PromptQueue.Cancel(replica, "s1", a.Id), Is.False);

        Assert.That(PromptQueue.Remove(replica, "s1", a.Id), Is.True);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "b" }));
        Assert.That(PromptQueue.Remove(replica, "s1", a.Id), Is.False);
    }

    [Test]
    public void Unreadable_rows_and_ties_are_handled()
    {
        var at = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        MeshUiState.Row Row(string item, string? value) =>
            new(MeshUiState.OwnerScope, MeshUiKeys.QueueItem("s1", item), value, value is null, 1, Guid.NewGuid(), "rig", null, at);
        var rows = new[]
        {
            Row("b", PromptQueue.ToJson(new("b", "tied b", "V", "omni", at, PromptQueue.Queued))),
            Row("a", PromptQueue.ToJson(new("a", "tied a", "V", "rig", at, PromptQueue.Queued))),
            Row("bad", "not json"),
            Row("other", PromptQueue.ToJson(new("mismatch", "x", "V", "rig", at, PromptQueue.Queued))),
            Row("gone", null),
        }.ToDictionary(r => r.Key);

        Assert.That(PromptQueue.Items(rows, "s1").Select(p => p.Text), Is.EqualTo(new[] { "tied a", "tied b" }), "a tie sorts by row key");
    }

    [Test]
    public void A_replica_reloaded_from_its_store_keeps_the_queue()
    {
        var store = Store();
        var first = new MeshUiReplica(store);
        var a = PromptQueue.Add(first, "s1", "a", "rig");
        PromptQueue.Add(first, "s1", "b", "rig");
        var c = PromptQueue.Add(first, "s1", "c", "rig");
        PromptQueue.Move(first, "s1", c.Id, 0);
        PromptQueue.Cancel(first, "s1", a.Id);

        var restarted = new MeshUiReplica(store);
        Assert.That(Texts(restarted), Is.EqualTo(new[] { "c", "b" }));
        Assert.That(restarted.Outbox.Select(o => o.Key), Is.All.StartsWith("queue/s1/"), "the edits still wait for the store");
    }

    [Test]
    public void A_queued_prompt_with_images_syncs_to_a_second_replica()
    {
        var first = new MeshUiReplica(null);
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var image = PromptImages.Put(first, "s1", png, ".PNG", 1024, temps.New());
        var a = PromptQueue.Add(first, "s1", "look at [Image #1]", "rig", images: [image]);
        Assert.That(image, Is.EqualTo(new QueuedImage(PromptImages.Sha256(png), "png", png.Length)));
        Assert.That(() => PromptImages.Put(first, "s1", new byte[2048], "png", 1024), Throws.ArgumentException, "over the size cap");

        var second = new MeshUiReplica(null);
        foreach (var row in first.Rows.Values) second.Apply(row with { Rev = 1 });
        var synced = PromptQueue.Get(second, "s1", a.Id)!;
        Assert.That(synced, Is.EqualTo(a));
        var path = PromptImages.Materialize(second, "s1", synced.Images[0], temps.New());
        Assert.That(File.ReadAllBytes(path!), Is.EqualTo(png), "the second node writes the image from its row");
    }

    [Test]
    public void Old_queue_json_still_parses_without_images()
    {
        var old = PromptQueue.Parse("""{"id":"a","text":"hi","order":"V","by":"rig","at":"2026-12-05T10:00:00Z","state":"queued"}""");
        Assert.That(old!.Images, Is.Empty);
    }

    [Test]
    public void Cancelling_drops_image_rows_no_other_item_names()
    {
        var replica = new MeshUiReplica(null);
        var dir = temps.New();
        var shared = PromptImages.Put(replica, "s1", [1, 2, 3], "png", 1024, dir);
        var own = PromptImages.Put(replica, "s1", [4, 5, 6], "jpg", 1024, dir);
        var a = PromptQueue.Add(replica, "s1", "a", "rig", images: [shared, own]);
        var b = PromptQueue.Add(replica, "s1", "b", "rig", images: [shared]);

        Assert.That(PromptQueue.Cancel(replica, "s1", a.Id), Is.True);
        Assert.That(replica.Value(MeshUiKeys.QueueImageKey("s1", own.Sha256)), Is.Null, "a's own image is dropped");
        Assert.That(replica.Value(MeshUiKeys.QueueImageKey("s1", shared.Sha256)), Is.Not.Null, "b still names the shared one");

        Assert.That(PromptQueue.Remove(replica, "s1", b.Id), Is.True);
        Assert.That(replica.Get(MeshUiKeys.QueueImageKey("s1", shared.Sha256))!.Deleted, Is.True);
    }
}
