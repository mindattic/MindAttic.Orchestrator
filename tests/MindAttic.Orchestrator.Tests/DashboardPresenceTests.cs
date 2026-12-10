using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T3682: presence, lock sync and the shared expand state run in Core, without WPF.</summary>
[TestFixture]
public sealed class DashboardPresenceTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private static void Push(MeshUiReplica to, string key, string? value, ref long rev, string machine = "omni") =>
        to.Apply(new MeshUiState.Row(MeshUiState.OwnerScope, key, value, value is null, ++rev, Guid.NewGuid(), machine, null, Now));

    [Test]
    public async Task A_window_reports_what_it_shows_through_core_and_a_blank_open_tab_is_refused()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });

        var reported = await model.Commands.InvokeAsync(ReportPresenceCommand.Name, new ReportPresenceCommand("s1", ["s1", "s2"], Now));
        var blank = await model.Commands.InvokeAsync(ReportPresenceCommand.Name, new ReportPresenceCommand(null, ["s1", " "], Now));

        Assert.That(reported.Ok, Is.True, string.Join(" ", reported.Problems));
        Assert.That(blank.Problems.Single(), Does.Contain("blank"));
    }

    [Test]
    public void The_presence_snapshot_marks_each_cli_with_every_other_live_member_showing_it()
    {
        var replica = new MeshUiReplica(null);
        var presence = new PresenceModel(new MeshUiFollower(replica, () => new OrchestratorSettings(), stream: false),
            new JsonStore(Path.Combine(temps.New(), "store")));
        var rev = 0L;
        Push(replica, MeshUiKeys.PresenceKey("omni"), MeshPresence.Value("s1", ["s1", "s2"], Now.AddSeconds(-5)), ref rev);
        Push(replica, MeshUiKeys.PresenceKey("zed"), MeshPresence.Value("s1", ["s1"], Now.AddSeconds(-5)), ref rev, "zed");
        Push(replica, MeshUiKeys.PresenceKey("snowcrash"), MeshPresence.Value("s2", ["s2"], Now), ref rev, "snowcrash");
        Push(replica, MeshUiKeys.PresenceKey("gone"), MeshPresence.Value("s2", ["s2"], Now), ref rev, "gone");
        Push(replica, MeshUiKeys.PresenceKey("old"), MeshPresence.Value("s2", ["s2"], Now.AddHours(-1)), ref rev, "old");

        var slice = presence.Snapshot(new("snowcrash", ["omni", "zed", "old"], ["omni"], null), Now, m => m.ToUpperInvariant());

        Assert.That(slice.Viewers.Keys, Is.EquivalentTo(new[] { "s1" }), "not this machine's own row, a non-member's or a stale one");
        Assert.That(slice.Viewers["s1"].Select(m => (m.Machine, m.Name)), Is.EqualTo(new[] { ("omni", "OMNI"), ("zed", "ZED") }));
        Assert.That(slice.Viewers["s1"].All(m => m.Colour is not null), Is.True, "each member has its presence colour");
        Assert.That(presence.Snapshot(null, Now, m => m), Is.SameAs(PresenceSlice.Empty), "nothing outside a mesh");
        Assert.That(presence.Publishing, Is.False, "nothing published before the first read");
    }

    [Test]
    public async Task A_chat_reported_beside_terminal_tabs_gets_its_marks_by_chat_id()
    {
        var dir = temps.New();
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir });
        var reported = await model.Commands.InvokeAsync(ReportPresenceCommand.Name, new ReportPresenceCommand("chat-7f3a", ["s1", "chat-7f3a"], Now));
        Assert.That(reported.Ok, Is.True, "a chat id is reported as a tab id is: " + string.Join(" ", reported.Problems));

        var (omni, here) = (new MeshUiReplica(null), new MeshUiReplica(null));
        Assert.That(new MeshPresence.Publisher(omni, "omni").Publish("chat-7f3a", ["s1", "chat-7f3a"], false, Now, 60), Is.True);
        var rev = 0L;
        foreach (var op in omni.Outbox) Push(here, op.Key, op.Value, ref rev);
        var presence = new PresenceModel(new MeshUiFollower(here, () => new OrchestratorSettings(), stream: false),
            new JsonStore(Path.Combine(temps.New(), "store")));

        var slice = presence.Snapshot(new("snowcrash", ["omni"], ["omni"], null), Now, m => m.ToUpperInvariant());

        Assert.That(slice.Viewers.Keys, Is.EquivalentTo(new[] { "chat-7f3a" }), "the chat on screen is marked, keyed by its chatId");
        Assert.That(slice.Viewers["chat-7f3a"].Select(m => (m.Machine, m.Name)), Is.EqualTo(new[] { ("omni", "OMNI") }));
    }

    [Test]
    public void An_expand_row_keyed_by_email_is_shared_across_nodes()
    {
        var (a, b) = (new MeshUiReplica(null), new MeshUiReplica(null));
        var onB = new RecordingScheduler();
        var (modelA, modelB) = (new ExpansionModel(a, new RecordingScheduler()), new ExpansionModel(b, onB));
        var changed = new List<(string, string?)>();
        modelB.Changed += (_, node) => changed.Add(node);

        modelA.SetExpanded(new("Omni", "Ryan@x.com", false));
        modelA.SetExpanded(new("Omni", null, false));
        var rev = 0L;
        foreach (var op in a.Outbox) Push(b, op.Key, op.Value, ref rev);

        Assert.That(changed, Is.Empty, "reported on the scheduler, not the thread that applied the row");
        onB.RunAll();
        Assert.That(changed, Is.EquivalentTo(new (string, string?)[] { ("omni", "ryan@x.com"), ("omni", null) }));
        Assert.That(modelB.Nodes.IsExpanded("OMNI", "ryan@x.com"), Is.False, "another node reads the row by the login's email");
        Assert.That(modelB.Nodes.IsNodeExpanded("omni"), Is.False);
        Assert.That(modelB.ShowShared("omni", "ryan@x.com", null, fallback: true), Is.False, "the shared row wins over this node's own state");
    }

    [Test]
    public void With_no_shared_row_a_node_writes_its_own_state_for_the_others_and_the_global_logins_old_key_still_holds()
    {
        var replica = new MeshUiReplica(null);
        var model = new ExpansionModel(replica, new RecordingScheduler());

        Assert.That(model.ShowShared("omni", "amy@x.com", null, fallback: false), Is.False);
        Assert.That(replica.Value(MeshUiKeys.SidebarExpand("omni", "amy@x.com")), Is.EqualTo("false"), "written for every other section");

        model.Nodes.Set("omni", "", false);
        Assert.That(model.ShowShared("omni", "Ryan@x.com", "ryan@x.com", fallback: true), Is.False, "M.ORCH-T3555's old key with no email");
        Assert.That(SetExpandedCommand.Name, Is.EqualTo("cmd.sidebar.setExpanded"));
    }

    [Test]
    public void Lock_rows_changed_in_a_batch_repaint_once_on_the_scheduler()
    {
        var replica = new MeshUiReplica(null);
        var scheduler = new RecordingScheduler();
        var locks = new LockSyncModel(replica, scheduler);
        var repaints = 0;
        locks.LocksChanged += (_, _) => repaints++;
        locks.Follow();
        locks.Follow();

        var rev = 0L;
        Push(replica, MeshUiKeys.LoginLock("amy@x.com"), "{}", ref rev);
        Push(replica, MeshUiKeys.LoginUnlockedWeek("amy@x.com"), "{}", ref rev);
        Push(replica, MeshUiKeys.SidebarExpandNode("omni"), "false", ref rev);
        Assert.That(repaints, Is.Zero);
        scheduler.RunAll();
        Assert.That(repaints, Is.EqualTo(1));

        Assert.That(LockSyncModel.IsLockKey(MeshUiKeys.LoginLock("amy@x.com")), Is.True);
        Assert.That(LockSyncModel.IsLockKey(MeshUiKeys.TabField("s1", "name")), Is.False);
    }

    private sealed class RecordingScheduler : IUiScheduler
    {
        private readonly List<Action> posted = [];

        public void Post(Action work) => posted.Add(work);

        public void PostIdle(Action work) => posted.Add(work);

        public void RunAll()
        {
            var now = posted.ToArray();
            posted.Clear();
            foreach (var work in now) work();
        }
    }
}
