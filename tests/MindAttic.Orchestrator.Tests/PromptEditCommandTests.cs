using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Ui.Dashboard.Prompts;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>cmd.prompts.edit</c> (M.ORCH-T4169), as WPF's PromptQueueModel.Edit: a queued prompt's text is replaced in place, and
/// a blank or unchanged text, an item being sent and one that is gone are refused.</summary>
[TestFixture]
public sealed class PromptEditCommandTests
{
    private static string[] Texts(MeshUiReplica replica) => [.. PromptQueue.Items(replica, "s1").Select(p => p.Text)];

    private static (MeshUiReplica Replica, QueuedPrompt A, QueuedPrompt B) Two()
    {
        var replica = new MeshUiReplica(null);
        return (replica, PromptQueue.Add(replica, "s1", "a", "rig"), PromptQueue.Add(replica, "s1", "b", "rig"));
    }

    [Test]
    public void An_edit_replaces_the_text_and_keeps_the_place()
    {
        var (replica, a, _) = Two();

        var changed = PromptCommands.Edit(replica, new PromptEdit("s1", a.Id, "a2"));

        Assert.That(changed, Is.True);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a2", "b" }));
    }

    [Test]
    public void A_blank_or_unchanged_text_is_refused()
    {
        var (replica, a, _) = Two();

        Assert.Multiple(() =>
        {
            Assert.That(PromptCommands.Edit(replica, new PromptEdit("s1", a.Id, "  ")), Is.False);
            Assert.That(PromptCommands.Edit(replica, new PromptEdit("s1", a.Id, "a")), Is.False);
            Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "b" }));
        });
    }

    [Test]
    public void An_item_being_sent_or_gone_or_in_another_queue_is_refused()
    {
        var (replica, a, b) = Two();
        PromptQueue.MarkSending(replica, "s1", a.Id);
        PromptQueue.Cancel(replica, "s1", b.Id);

        Assert.Multiple(() =>
        {
            Assert.That(PromptCommands.Edit(replica, new PromptEdit("s1", a.Id, "a2")), Is.False);
            Assert.That(PromptCommands.Edit(replica, new PromptEdit("s1", b.Id, "b2")), Is.False);
            Assert.That(PromptCommands.Edit(replica, new PromptEdit("s2", a.Id, "a2")), Is.False);
            Assert.That(PromptCommands.Edit(replica, new PromptEdit("s1", "", "x")), Is.False);
            Assert.That(Texts(replica), Is.EqualTo(new[] { "a" }));
        });
    }
}
