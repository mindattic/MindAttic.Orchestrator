using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Prompts;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3685: the prompt queue and compose draft run in Core with no WPF: <see cref="PromptQueueModel"/> follows one CLI's
/// queue in the shared UI replica and reorders, delivers now and removes it (never an item already being sent);
/// <see cref="PromptCommands.Enqueue"/> queues a prompt on every target with the images its text names, each stored in that target's
/// queue; <see cref="PromptComposeDraft"/> attaches and submits a draft.</summary>
public sealed class PromptQueueModelTests
{
    private readonly TempDirs temp = new();

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    private static string[] Texts(PromptQueueModel model) => [.. model.Items.Select(p => p.Text)];

    [Test]
    public void It_follows_its_own_queue_and_raises_through_the_dispatch()
    {
        var replica = new MeshUiReplica(null);
        var posted = new List<Action>();
        using var model = new PromptQueueModel(replica, "s1", posted.Add);
        var raised = 0;
        model.Changed += () => raised++;

        PromptQueue.Add(replica, "s1", "a", "rig");
        PromptQueue.Add(replica, "s2", "elsewhere", "rig");
        Assert.That(posted, Has.Count.EqualTo(1), "another CLI's queue isn't this one's");
        Assert.That(raised, Is.Zero, "raised only when the dispatch runs it");
        posted.ForEach(run => run());
        Assert.That(raised, Is.EqualTo(1));

        var state = model.State;
        Assert.That(state.SessionId, Is.EqualTo("s1"));
        Assert.That(state.Items.Select(p => p.Text), Is.EqualTo(new[] { "a" }));
        Assert.That(state.CountText, Is.EqualTo("1 queued"));

        model.Dispose();
        PromptQueue.Add(replica, "s1", "b", "rig");
        Assert.That(posted, Has.Count.EqualTo(1), "a disposed model stops following");
    }

    [Test]
    public void Reorder_deliver_now_and_remove_keep_queue_order_and_refuse_an_item_being_sent()
    {
        var replica = new MeshUiReplica(null);
        using var model = new PromptQueueModel(replica, "s1", run => run());
        var a = model.Add("a", "rig", []);
        var b = model.Add("b", "rig", []);
        var c = model.Add("c", "rig", []);
        Assert.That(Texts(model), Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(PromptQueueModel.CountTextOf(0), Is.Empty);

        Assert.That(PromptCommands.Reorder(replica, new("s1", a.Id, 2)), Is.True);
        Assert.That(Texts(model), Is.EqualTo(new[] { "b", "c", "a" }));
        Assert.That(model.MoveBy(c.Id, -1), Is.True);
        Assert.That(Texts(model), Is.EqualTo(new[] { "c", "b", "a" }));
        Assert.That(model.MoveBy(c.Id, -1), Is.False, "already first");

        Assert.That(PromptCommands.DeliverNow(replica, new("s1", a.Id)), Is.True);
        Assert.That(Texts(model), Is.EqualTo(new[] { "a", "c", "b" }));

        PromptQueue.MarkSending(replica, "s1", a.Id, "rig");
        Assert.That(model.CanChange(a.Id), Is.False);
        Assert.That(model.Move(a.Id, 2), Is.False);
        Assert.That(model.DeliverNow(a.Id), Is.False);
        Assert.That(model.Cancel(a.Id), Is.False);
        Assert.That(model.Edit(a.Id, "a2"), Is.False);
        Assert.That(PromptCommands.DeliverNow(replica, new("s1", b.Id)), Is.True);
        Assert.That(Texts(model), Is.EqualTo(new[] { "b", "a", "c" }), "deliver now puts it first");

        Assert.That(model.Edit(c.Id, "c"), Is.False, "unchanged");
        Assert.That(model.Edit(c.Id, "c2"), Is.True);
        Assert.That(PromptCommands.Remove(replica, new("s1", b.Id)), Is.True);
        Assert.That(PromptCommands.Remove(replica, new("s1", b.Id)), Is.False, "gone");
        Assert.That(Texts(model), Is.EqualTo(new[] { "a", "c2" }));
    }

    [Test]
    public void Enqueue_queues_on_every_target_with_the_images_its_text_names()
    {
        var replica = new MeshUiReplica(null);
        var cache = temp.New();
        byte[] first = [1, 2, 3], second = [4, 5];
        var result = PromptCommands.Enqueue(replica,
            new(["s1", "s2", "s1", " "], "see [Image #2]\r\nthen [Image #1]", [new(first, "png", "one"), new(second, "png", "two")]),
            "rig", 1024, cache);

        Assert.That(result.Problems, Is.Empty);
        Assert.That(result.Queued.Select(p => p.Text), Is.EqualTo(new[] { "see [Image #1]\nthen [Image #2]", "see [Image #1]\nthen [Image #2]" }));
        foreach (var session in new[] { "s1", "s2" })
        {
            var item = PromptQueue.Items(replica, session).Single();
            Assert.That(item.By, Is.EqualTo("rig"));
            Assert.That(item.Images.Select(i => i.Sha256), Is.EqualTo(new[] { PromptImages.Sha256(second), PromptImages.Sha256(first) }));
            Assert.That(PromptImages.Bytes(replica, session, PromptImages.Sha256(first)), Is.EqualTo(first), $"{session} holds its own image rows");
        }
    }

    [Test]
    public void Enqueue_queues_nothing_for_blank_text_no_target_or_an_image_over_the_cap()
    {
        var replica = new MeshUiReplica(null);
        var cache = temp.New();

        var blank = PromptCommands.Enqueue(replica, new(["s1"], "  \n", []), "rig", 1024, cache);
        var untargeted = PromptCommands.Enqueue(replica, new([], "hi", []), "rig", 1024, cache);
        var big = PromptCommands.Enqueue(replica, new(["s1"], "hi [Image #1]", [new(new byte[2048], "png", "The image")]), "rig", 1024, cache);

        Assert.That(blank.Queued, Is.Empty);
        Assert.That(blank.Problems, Is.Not.Empty);
        Assert.That(untargeted.Queued, Is.Empty);
        Assert.That(untargeted.Problems, Is.Not.Empty);
        Assert.That(big.Queued, Is.Empty);
        Assert.That(big.Problems.Single(), Does.Contain("held to 1 KB"));
        Assert.That(PromptQueue.Items(replica, "s1"), Is.Empty);
        Assert.That(replica.Rows.Keys.Any(k => k.StartsWith(MeshUiKeys.QueueImagePrefix("s1"), StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void A_draft_attaches_images_then_submits_the_ones_its_text_still_names()
    {
        var replica = new MeshUiReplica(null);
        using var model = new PromptQueueModel(replica, "s1", run => run());
        var draft = new PromptComposeDraft(model);
        var cache = temp.New();

        var added = draft.Attach([new([1], "png", "one"), new([], "png", "empty"), new([2], "png", "two")], ["The clipboard was busy."], 1024, cache);
        Assert.That(added.Select(i => i.Label), Is.EqualTo(new[] { "[Image #1]", "[Image #2]" }));
        Assert.That(draft.Images, Has.Count.EqualTo(2));
        Assert.That(draft.Message, Does.StartWith("The clipboard was busy.").And.Contain("empty is empty."));

        Assert.That(draft.Submit("rig"), Is.Null, "a blank draft queues nothing");
        draft.Text = "only [Image #2]";
        var queued = draft.Submit("rig");
        Assert.That(queued, Is.Not.Null);
        Assert.That(queued!.Text, Is.EqualTo("only [Image #1]"));
        Assert.That(queued.Images.Select(i => i.Sha256), Is.EqualTo(new[] { PromptImages.Sha256([2]) }));
        Assert.That(draft.Text, Is.Empty);
        Assert.That(draft.Images, Is.Empty);
        Assert.That(draft.Message, Is.Empty);
        Assert.That(model.Items.Single().Id, Is.EqualTo(queued.Id));
    }
    [Test]
    public void A_queued_image_comes_back_as_a_data_url_of_its_bytes()
    {
        var replica = new MeshUiReplica(null);
        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var image = PromptImages.Put(replica, "s1", bytes, "png", 1024, temp.New());

        Assert.Multiple(() =>
        {
            Assert.That(PromptCommands.ImageDataUrl(replica, new("s1", image.Sha256, "png"), 1024),
                Is.EqualTo("data:image/png;base64," + Convert.ToBase64String(bytes)));
            Assert.That(PromptCommands.ImageDataUrl(replica, new("s1", image.Sha256, ".JPG"), 1024), Does.StartWith("data:image/jpeg;base64,"));
            Assert.That(PromptCommands.ImageDataUrl(replica, new("s2", image.Sha256), 1024), Is.Null);
            Assert.That(PromptCommands.ImageDataUrl(replica, new("s1", image.Sha256), 4), Is.Null);
        });
    }

    [Test]
    public void The_compose_boxs_send_queues_its_pasted_images_on_each_cli_and_says_why_not()
    {
        var replica = new MeshUiReplica(null);
        var cache = temp.New();
        byte[] bytes = [1, 2, 3];
        var pasted = new ComposedPromptImage("clip", "image/jpeg", Convert.ToBase64String(bytes));

        var sent = PromptCommands.Queue(replica, new(["s1", "s2", "s1"], "look [Image #1]", [pasted]), "rig", 1024, cache);
        var notBase64 = PromptCommands.Queue(replica, new(["s3"], "look [Image #1]", [pasted with { DataBase64 = "not base64!" }]), "rig", 1024, cache);
        var big = PromptCommands.Queue(replica, new(["s3"], "look [Image #1]", [pasted with { DataBase64 = Convert.ToBase64String(new byte[2048]) }]), "rig", 1024, cache);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.EqualTo(new PromptQueued(["s1", "s2"], [])).Using<PromptQueued>((a, b) => a.Queued.SequenceEqual(b.Queued) && a.Problems.SequenceEqual(b.Problems)));
            Assert.That(PromptQueue.Items(replica, "s2").Single().Images.Single(), Is.EqualTo(new QueuedImage(PromptImages.Sha256(bytes), "jpg", 3)));
            Assert.That(notBase64.Queued, Is.Empty);
            Assert.That(notBase64.Problems.Single(), Does.Contain("clip"));
            Assert.That(big.Queued, Is.Empty);
            Assert.That(big.Problems.Single(), Does.Contain("held to 1 KB"));
            Assert.That(PromptQueue.Items(replica, "s3"), Is.Empty);
        });
    }
}
