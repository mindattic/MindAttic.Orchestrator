using MindAttic.Orchestrator.Billing;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><c>orchestrator clis queue list|add|move|edit|cancel</c> (M.ORCH-T3153): each verb's effect on the shared UI replica,
/// an unknown item refused with exit 4, and an unknown TARGET refused with why.</summary>
public sealed class PromptQueueCommandsTests
{
    private static string[] Texts(MeshUiReplica replica, string session = "s1") => [.. PromptQueue.Items(replica, session).Select(p => p.Text)];

    private static (MeshUiReplica Replica, QueuedPrompt A, QueuedPrompt B, QueuedPrompt C) Three()
    {
        var replica = new MeshUiReplica(null);
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        var b = PromptQueue.Add(replica, "s1", "b", "rig");
        var c = PromptQueue.Add(replica, "s1", "c", "rig");
        return (replica, a, b, c);
    }

    [Test]
    public void Add_queues_last_and_names_the_row_it_wrote()
    {
        var (replica, _, _, _) = Three();

        var outcome = PromptQueueCli.Add(replica, "s1", "d", "omni");

        Assert.That(outcome.Exit, Is.Zero);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "b", "c", "d" }));
        Assert.That(outcome.Key, Is.EqualTo(MeshUiKeys.QueueItem("s1", outcome.Item!.Id)));
        Assert.That(replica.Pending(outcome.Key!), Is.Not.Null, "the add waits in the outbox for the flush");
        Assert.That(outcome.Item.By, Is.EqualTo("omni"));
        Assert.That(outcome.Message, Does.Contain("position 4"));
    }

    [Test]
    public void List_prints_position_id_state_who_and_text()
    {
        var (replica, a, _, c) = Three();

        var lines = PromptQueueCli.ListLines(PromptQueue.Items(replica, "s1")).ToList();

        Assert.That(lines, Has.Count.EqualTo(3));
        Assert.That(lines[0], Is.EqualTo($"1  {a.Id}  queued  rig  a"));
        Assert.That(lines[2], Does.StartWith($"3  {c.Id}"));
        Assert.That(PromptQueueCli.ListJson("s1", PromptQueue.Items(replica, "s1")), Does.Contain("\"position\": 2").And.Contain(a.Id));
    }

    [Test]
    public void Move_goes_before_after_first_or_last()
    {
        var (replica, a, b, c) = Three();

        Assert.That(PromptQueueCli.Move(replica, "s1", c.Id, new(First: true)).Exit, Is.Zero);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "c", "a", "b" }));
        Assert.That(PromptQueueCli.Move(replica, "s1", c.Id, new(Last: true)).Exit, Is.Zero);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(PromptQueueCli.Move(replica, "s1", a.Id, new(After: b.Id)).Exit, Is.Zero);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "b", "a", "c" }));
        var outcome = PromptQueueCli.Move(replica, "s1", c.Id[..6], new(Before: b.Id));
        Assert.That(outcome.Exit, Is.Zero, "a unique start of an id names the item");
        Assert.That(Texts(replica), Is.EqualTo(new[] { "c", "b", "a" }));
        Assert.That(outcome.Message, Does.Contain("position 1"));
    }

    [Test]
    public void Move_needs_exactly_one_place_and_not_itself()
    {
        var (replica, a, _, _) = Three();

        Assert.That(PromptQueueCli.Move(replica, "s1", a.Id, new()).Exit, Is.EqualTo(4));
        Assert.That(PromptQueueCli.Move(replica, "s1", a.Id, new(First: true, Last: true)).Exit, Is.EqualTo(4));
        Assert.That(PromptQueueCli.Move(replica, "s1", a.Id, new(Before: a.Id)).Message, Does.Contain("itself"));
        Assert.That(PromptQueueCli.Move(replica, "s1", a.Id, new(After: "nope")).Exit, Is.EqualTo(4));
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "b", "c" }), "a refused move writes nothing");
    }

    [Test]
    public void Edit_replaces_the_text_in_place()
    {
        var (replica, _, b, _) = Three();

        var outcome = PromptQueueCli.Edit(replica, "s1", b.Id, "B!");

        Assert.That(outcome.Exit, Is.Zero);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "B!", "c" }));
        Assert.That(PromptQueue.Get(replica, "s1", b.Id)!.Order, Is.EqualTo(b.Order));
    }

    [Test]
    public void Cancel_leaves_a_tombstone()
    {
        var (replica, a, _, _) = Three();

        var outcome = PromptQueueCli.Cancel(replica, "s1", a.Id);

        Assert.That(outcome.Exit, Is.Zero);
        Assert.That(Texts(replica), Is.EqualTo(new[] { "b", "c" }));
        Assert.That(replica.Get(MeshUiKeys.QueueItem("s1", a.Id))!.Deleted, Is.True);
    }

    [Test]
    public void An_item_being_sent_cant_be_edited_or_cancelled()
    {
        var (replica, a, _, _) = Three();
        PromptQueue.MarkSending(replica, "s1", a.Id);

        Assert.That(PromptQueueCli.Edit(replica, "s1", a.Id, "x").Exit, Is.EqualTo(4));
        Assert.That(PromptQueueCli.Cancel(replica, "s1", a.Id).Message, Does.Contain("being sent"));
        Assert.That(Texts(replica), Is.EqualTo(new[] { "a", "b", "c" }));
    }

    [Test]
    public void An_unknown_item_is_exit_4_and_writes_nothing()
    {
        var (replica, _, _, _) = Three();
        var before = replica.Outbox.Count;

        foreach (var outcome in new[]
                 {
                     PromptQueueCli.Move(replica, "s1", "nope", new(First: true)),
                     PromptQueueCli.Edit(replica, "s1", "nope", "x"),
                     PromptQueueCli.Cancel(replica, "s1", "nope"),
                     PromptQueueCli.Cancel(replica, "s2", "nope"),
                 })
        {
            Assert.That(outcome.Exit, Is.EqualTo(4));
            Assert.That(outcome.Message, Does.Contain("No item nope"));
            Assert.That(outcome.Key, Is.Null);
        }
        Assert.That(replica.Outbox, Has.Count.EqualTo(before));
    }

    [Test]
    public void A_start_shared_by_two_ids_is_ambiguous()
    {
        var items = new[]
        {
            new QueuedPrompt("ab12", "x", "a0", "rig", DateTime.UtcNow, PromptQueue.Queued),
            new QueuedPrompt("ab34", "y", "a1", "rig", DateTime.UtcNow, PromptQueue.Queued),
        };
        Assert.That(PromptQueueCli.Find(items, "s1", "ab").Error, Does.Contain("starts 2"));
        Assert.That(PromptQueueCli.Find(items, "s1", "AB34").Item, Is.EqualTo(items[1]));
    }

    // ── TARGET ─────────────────────────────────────────────────────────

    private static CliRow Row(int pid, string repo) => new(pid, "s-" + pid, repo, @"D:\Repo", BillingModes.Team, true, true, ["*"], false, null);

    [Test]
    public void A_target_resolves_to_its_hosted_session_id()
    {
        var parents = new Dictionary<int, int> { [700] = 500 };
        var sessions = new[] { new TermSessionRecord { Id = "abc", HostPid = 500 } };
        var rows = new MeshUiReplica(null).Rows;

        Assert.That(PromptQueueTarget.Local([Row(700, "Prose")], sessions, rows, "prose", parents).SessionId, Is.EqualTo("abc"));
        Assert.That(PromptQueueTarget.Local([Row(700, "Prose")], sessions, rows, "700", parents).SessionId, Is.EqualTo("abc"));
        Assert.That(PromptQueueTarget.Local([], sessions, rows, "abc", parents).SessionId, Is.EqualTo("abc"), "a hosted session's own id");
    }

    [Test]
    public void A_session_id_with_a_queue_resolves_to_itself()
    {
        var replica = new MeshUiReplica(null);
        PromptQueue.Add(replica, "remote-session", "x", "rig");

        Assert.That(PromptQueueTarget.Local([], [], replica.Rows, "remote-session").SessionId, Is.EqualTo("remote-session"));
    }

    [Test]
    public void An_unknown_target_is_an_error_not_a_guess()
    {
        var rows = new MeshUiReplica(null).Rows;

        var (id, error) = PromptQueueTarget.Local([Row(700, "Prose")], [], rows, "Nowhere", new Dictionary<int, int>());
        Assert.That(id, Is.Null);
        Assert.That(error, Does.Contain("No open CLI matches Nowhere"));

        (id, error) = PromptQueueTarget.Local([Row(700, "Prose")], [new TermSessionRecord { Id = "abc", HostPid = 1 }], rows, "Prose", new Dictionary<int, int>());
        Assert.That(id, Is.Null);
        Assert.That(error, Does.Contain("isn't running under a TermHost"));

        Assert.That(PromptQueueTarget.Local([], [], rows, " ").Error, Does.Contain("Name a target"));
    }
}
