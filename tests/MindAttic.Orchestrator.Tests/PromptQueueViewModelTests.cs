using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3166: a pane's <see cref="PromptQueueViewModel"/> follows its CLI's <c>queue/{sessionId}/</c> rows in the shared UI
/// replica (local edits and rows another node pushed alike), adding, reordering and removing items, and its "N queued" count text
/// follows; <see cref="TerminalsViewModel"/> gives each pane the one queue of its session id (a mirrored pane's remote one). Its move,
/// edit and cancel commands (M.ORCH-T3167) each write one replica edit and refuse an item already being sent.</summary>
public sealed class PromptQueueViewModelTests
{
    private readonly TempDirs temp = new();

    [TearDown]
    public void TearDown() => temp.DeleteAll();

    private static string[] Texts(PromptQueueViewModel vm) => [.. vm.Items.Select(p => p.Text)];

    [Test]
    public void A_replica_change_adds_reorders_and_removes_items_and_the_count_text_follows()
    {
        var replica = new MeshUiReplica(null);
        using var vm = new PromptQueueViewModel(replica, "s1", run => run());
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.That(vm.Items, Is.Empty);
        Assert.That(vm.CountText, Is.Empty);
        Assert.That(vm.HasItems, Is.False);

        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        var b = PromptQueue.Add(replica, "s1", "b", "rig");
        var c = PromptQueue.Add(replica, "s1", "c", "omni");
        PromptQueue.Add(replica, "s2", "elsewhere", "rig");
        Assert.That(Texts(vm), Is.EqualTo(new[] { "a", "b", "c" }), "another CLI's queue isn't this pane's");
        Assert.That(vm.CountText, Is.EqualTo("3 queued"));
        Assert.That(vm.HasItems, Is.True);
        Assert.That(raised, Does.Contain(nameof(PromptQueueViewModel.CountText)));

        var item = vm.Items[2];
        PromptQueue.Move(replica, "s1", c.Id, 0);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "c", "a", "b" }));
        Assert.That(vm.Items[0].Id, Is.EqualTo(item.Id));

        PromptQueue.Edit(replica, "s1", a.Id, "a2");
        Assert.That(Texts(vm), Is.EqualTo(new[] { "c", "a2", "b" }));

        raised.Clear();
        PromptQueue.Cancel(replica, "s1", b.Id);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "c", "a2" }));
        Assert.That(vm.CountText, Is.EqualTo("2 queued"));
        Assert.That(raised, Does.Contain(nameof(PromptQueueViewModel.CountText)));

        PromptQueue.Remove(replica, "s1", a.Id);
        PromptQueue.Remove(replica, "s1", c.Id);
        Assert.That(vm.Items, Is.Empty);
        Assert.That(vm.CountText, Is.Empty);
        Assert.That(vm.HasItems, Is.False);
    }

    [Test]
    public void A_row_another_node_pushed_shows_and_its_tombstone_takes_it_away()
    {
        var replica = new MeshUiReplica(null);
        using var vm = new PromptQueueViewModel(replica, "s1", run => run());
        var prompt = new QueuedPrompt("x1", "from omni", FractionalIndex.After(null), "omni", DateTime.UtcNow, PromptQueue.Queued);
        var key = MeshUiKeys.QueueItem("s1", prompt.Id);

        replica.Apply(new MeshUiState.Row(replica.Scope, key, PromptQueue.ToJson(prompt), false, 1, Guid.NewGuid(), "omni", null, DateTime.UtcNow));
        Assert.That(Texts(vm), Is.EqualTo(new[] { "from omni" }));
        Assert.That(vm.CountText, Is.EqualTo("1 queued"));

        replica.Apply(new MeshUiState.Row(replica.Scope, key, null, true, 2, Guid.NewGuid(), "omni", null, DateTime.UtcNow));
        Assert.That(vm.Items, Is.Empty);
        Assert.That(vm.CountText, Is.Empty);
    }

    [Test]
    public void A_change_is_reread_through_the_dispatcher_and_a_disposed_queue_stops_following()
    {
        var replica = new MeshUiReplica(null);
        var posted = new List<Action>();
        var vm = new PromptQueueViewModel(replica, "s1", posted.Add);
        PromptQueue.Add(replica, "s1", "a", "rig");
        Assert.That(vm.Items, Is.Empty, "the re-read waits for the UI thread");
        Assert.That(posted, Has.Count.EqualTo(1));
        posted[0]();
        Assert.That(Texts(vm), Is.EqualTo(new[] { "a" }));

        vm.Dispose();
        PromptQueue.Add(replica, "s1", "b", "rig");
        Assert.That(posted, Has.Count.EqualTo(1));
    }

    [Test]
    public void Move_edit_and_cancel_commands_write_one_replica_edit_each()
    {
        var replica = new MeshUiReplica(null);
        using var vm = new PromptQueueViewModel(replica, "s1", run => run());
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        var b = PromptQueue.Add(replica, "s1", "b", "rig");
        var c = PromptQueue.Add(replica, "s1", "c", "omni");

        vm.MoveUpCommand.Execute(vm.Items[2]);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "a", "c", "b" }));
        Assert.That(PromptQueue.Parse(replica.Pending(MeshUiKeys.QueueItem("s1", c.Id))!.Value)!.Order, Is.EqualTo(vm.Items[1].Order),
            "the move is one write of the moved item's row");
        vm.MoveDownCommand.Execute(vm.Items[0]);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "c", "a", "b" }));
        Assert.That(vm.MoveUpCommand.CanExecute(vm.Items[0]), Is.True);
        vm.MoveUpCommand.Execute(vm.Items[0]);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "c", "a", "b" }), "the first can't go earlier");
        Assert.That(vm.Move(vm.Items[0], 5), Is.True);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "a", "b", "c" }), "past the end is last");

        Assert.That(vm.Edit(vm.Items[1], "b2"), Is.True);
        Assert.That(PromptQueue.Get(replica, "s1", b.Id)!.Text, Is.EqualTo("b2"));
        Assert.That(vm.Edit(vm.Items[1], "b2"), Is.False, "unchanged text writes nothing");
        Assert.That(vm.Edit(vm.Items[1], "  "), Is.False, "blank text writes nothing");
        Assert.That(PromptQueue.Get(replica, "s1", b.Id)!.Text, Is.EqualTo("b2"));

        vm.CancelCommand.Execute(vm.Items[0]);
        Assert.That(Texts(vm), Is.EqualTo(new[] { "b2", "c" }));
        Assert.That(replica.Pending(MeshUiKeys.QueueItem("s1", a.Id))!.Deleted, Is.True, "cancelling writes a tombstone");
    }

    [Test]
    public void An_item_being_sent_refuses_move_edit_and_cancel()
    {
        var replica = new MeshUiReplica(null);
        using var vm = new PromptQueueViewModel(replica, "s1", run => run());
        var a = PromptQueue.Add(replica, "s1", "a", "rig");
        PromptQueue.Add(replica, "s1", "b", "rig");
        PromptQueue.MarkSending(replica, "s1", a.Id, "rig");
        var key = MeshUiKeys.QueueItem("s1", a.Id);
        var before = replica.Pending(key)!;
        var sending = vm.Items[0];
        Assert.That(sending.IsSending, Is.True);

        Assert.That(vm.CanChange(sending), Is.False);
        Assert.That(vm.Move(sending, 1), Is.False);
        Assert.That(vm.MoveBy(sending, 1), Is.False);
        vm.MoveDownCommand.Execute(sending);
        Assert.That(vm.Edit(sending, "changed"), Is.False);
        Assert.That(vm.Cancel(sending), Is.False);
        vm.CancelCommand.Execute(sending);

        Assert.That(replica.Pending(key), Is.EqualTo(before), "nothing was written over the sending item");
        Assert.That(Texts(vm), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(vm.CanChange(vm.Items[1]), Is.True, "the queued one behind it still can");
    }

    [Test, Apartment(ApartmentState.STA)]
    public void Each_pane_gets_the_one_queue_of_its_session_id_and_its_tab_count_follows()
    {
        var replica = new MeshUiReplica(null);
        var terminals = new TerminalsViewModel { QueueDispatch = run => run() };
        terminals.QueueReplica = replica;
        var one = new TerminalPaneViewModel(new PaneRequest("T1", temp.New()) { CommandLine = "cmd.exe" });
        var two = new TerminalPaneViewModel(new PaneRequest("T2", temp.New()) { CommandLine = "cmd.exe" });
        try
        {
            terminals.Panes.Add(one);
            terminals.Panes.Add(two);
            Assert.That(one.Queue, Is.Null, "no session known yet");

            one.SessionId = "s1";
            two.SessionId = "s2";
            terminals.SyncQueues();
            Assert.That(one.Queue!.SessionId, Is.EqualTo("s1"));
            Assert.That(terminals.QueueOf("s1"), Is.SameAs(one.Queue));
            Assert.That(one.QueueCountText, Is.Empty);
            Assert.That(one.HasQueue, Is.False);

            var raised = new List<string?>();
            one.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            PromptQueue.Add(replica, "s1", "a", "rig");
            PromptQueue.Add(replica, "s1", "b", "omni");
            Assert.That(one.QueueCountText, Is.EqualTo("2 queued"));
            Assert.That(one.HasQueue, Is.True);
            Assert.That(raised, Does.Contain(nameof(TerminalPaneViewModel.QueueCountText)));
            Assert.That(two.QueueCountText, Is.Empty);

            var queue = one.Queue;
            terminals.Panes.Remove(one);
            Assert.That(terminals.QueueOf("s1"), Is.Null, "a queue no pane shows is let go");
            Assert.That(one.Queue, Is.SameAs(queue), "the removed pane keeps what it had; only the list lets go");
        }
        finally
        {
            one.DisposeControl();
            two.DisposeControl();
        }
    }
}
