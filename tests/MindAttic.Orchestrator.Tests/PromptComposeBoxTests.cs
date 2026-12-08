using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Prompts;
using MindAttic.Orchestrator.Wpf;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3335: the dashboard's compose box queues its draft on the selected CLI's queue with the images its text still
/// names (renumbered in the order it names them), attaches clipboard images as <c>[Image #k]</c>, and refuses one over the size cap
/// with a message instead of storing it.</summary>
public sealed class PromptComposeBoxTests
{
    private readonly TempDirs temp = new();

    [SetUp]
    public void SetUp() => PromptComposeBox.CacheDirectory = temp.New();

    [TearDown]
    public void TearDown()
    {
        PromptComposeBox.CacheDirectory = null;
        PromptComposeBox.By = () => Environment.MachineName;
        temp.DeleteAll();
    }

    private static QueuedImage Image(string sha) => new(sha, "png", 10);

    [Test]
    public void Finish_renumbers_placeholders_by_first_mention_and_drops_images_no_longer_named()
    {
        var images = new[] { Image("a"), Image("b"), Image("c") };
        var (text, kept) = PromptComposeBox.Finish("see [Image #3] and\r\n[Image #1], again [Image #3], [Image #9]", images);
        Assert.That(text, Is.EqualTo("see [Image #1] and\n[Image #2], again [Image #1], [Image #9]"));
        Assert.That(kept.Select(i => i.Sha256), Is.EqualTo(new[] { "c", "a" }));
    }

    [Test]
    public void Attach_then_Submit_queues_the_draft_with_its_images_and_clears_the_box()
    {
        var replica = new MeshUiReplica(null);
        using var queue = new PromptQueueViewModel(replica, "s1", run => run());
        var box = queue.Compose;
        PromptComposeBox.By = () => "rig";

        var tags = box.Attach([new ClipImage([1, 2, 3], "png", "The image")], [], 1024);
        Assert.That(tags, Is.EqualTo("[Image #1]"));
        Assert.That(box.HasImages, Is.True);
        Assert.That(box.Message, Is.Empty);

        box.Text = "look " + tags;
        Assert.That(box.Submit(), Is.True);
        var item = PromptQueue.Items(replica, "s1").Single();
        Assert.That(item.Text, Is.EqualTo("look [Image #1]"));
        Assert.That(item.By, Is.EqualTo("rig"));
        Assert.That(item.Images.Select(i => i.Sha256), Is.EqualTo(new[] { PromptImages.Sha256([1, 2, 3]) }));
        Assert.That(box.Text, Is.Empty);
        Assert.That(box.HasImages, Is.False);
    }

    [Test]
    public void An_image_over_the_cap_is_refused_with_a_message_and_a_blank_draft_queues_nothing()
    {
        var replica = new MeshUiReplica(null);
        using var queue = new PromptQueueViewModel(replica, "s1", run => run());
        var box = queue.Compose;

        var tags = box.Attach([new ClipImage(new byte[2048], "png", "The image")], [], 1024);
        Assert.That(tags, Is.Empty);
        Assert.That(box.HasImages, Is.False);
        Assert.That(box.Message, Does.Contain("held to 1 KB").And.Contain("PromptImageMaxKB"));
        Assert.That(replica.Rows.Keys.Any(k => k.StartsWith(MeshUiKeys.QueueImagePrefix("s1"), StringComparison.Ordinal)), Is.False);

        box.Text = "  \r\n ";
        Assert.That(box.Submit(), Is.False);
        Assert.That(PromptQueue.Items(replica, "s1"), Is.Empty);
    }
}
