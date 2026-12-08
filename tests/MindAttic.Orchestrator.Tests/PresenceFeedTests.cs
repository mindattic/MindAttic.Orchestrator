using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4074: the presence slice worked out in Core, after each mesh read and presence row change, with no WPF.</summary>
[TestFixture]
public sealed class PresenceFeedTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private DashboardModel Model(Func<DateTime, MeshDashboardRead?>? mesh = null, Func<DateTime, PresenceSlice?>? presence = null)
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            { ReadMesh = mesh ?? (static _ => null), ReadPresence = presence };
    }

    private static PresenceSlice Marks(string session, params string[] machines) =>
        new(new Dictionary<string, IReadOnlyList<PresenceMarkInfo>> { [session] = [.. machines.Select(m => new PresenceMarkInfo(m, m, null))] });

    private static void Push(MeshUiReplica to, string machine, string? shown, DateTime at, ref long rev) =>
        to.Apply(new MeshUiState.Row(MeshUiState.OwnerScope, MeshUiKeys.PresenceKey(machine), MeshPresence.Value(shown, shown is null ? [] : [shown], at),
            false, ++rev, Guid.NewGuid(), machine, null, at));

    [Test]
    public void A_pass_puts_the_read_slice_in_and_a_null_or_failed_read_keeps_it()
    {
        var reads = new Queue<Func<PresenceSlice?>>([() => Marks("s1", "far-pc"), () => null, () => throw new InvalidOperationException("down")]);
        var model = Model(presence: _ => reads.Dequeue()());
        var feed = model.PresenceFeed;

        feed.Pass(DateTime.UtcNow);
        var first = model.Presence.Source.Value;
        feed.Pass(DateTime.UtcNow);
        feed.Pass(DateTime.UtcNow);

        Assert.That(first.Viewers["s1"].Single().Machine, Is.EqualTo("far-pc"));
        Assert.That(model.Presence.Source.Value, Is.SameAs(first));
    }

    [Test]
    public void The_default_read_marks_each_cli_with_the_other_members_showing_it_named_as_the_sidebar_names_them()
    {
        var now = DateTime.UtcNow;
        var mesh = new MeshDashboardRead("here-pc", [new MeshLogins.Row("far-pc", "cat@example.com", true, now)], ["here-pc", "far-pc", "other-pc"], [], [],
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["far-pc"] = "FarBox" }, [], 120, false, now, 300, false, 60, [], "");
        var model = Model(mesh: _ => mesh);
        var replica = model.MeshUi.Replica;
        var rev = 0L;
        Push(replica, "far-pc", "s1", now, ref rev);
        Push(replica, "other-pc", "s1", now, ref rev);
        Push(replica, "here-pc", "s1", now, ref rev);
        Push(replica, "stranger", "s2", now, ref rev);
        var read = PresenceFeed.Reader(model);

        Assert.That(read(now), Is.SameAs(PresenceSlice.Empty), "nothing before the first mesh read");
        model.MeshFeed.Tick();
        var slice = read(now)!;

        Assert.That(slice.Viewers.Keys, Is.EquivalentTo(new[] { "s1" }), "not this machine's own row nor a non-member's");
        Assert.That(slice.Viewers["s1"].Select(m => (m.Machine, m.Name)), Is.EquivalentTo(new[] { ("far-pc", "FarBox"), ("other-pc", "Other-pc") }));
        Assert.That(slice.Viewers["s1"].All(m => m.Colour is not null), Is.True, "each member in its presence colour");
        Assert.That(model.Presence.Source.Value, Is.SameAs(slice), "published as the presence slice");
    }

    [Test]
    public async Task Once_started_a_mesh_read_and_a_presence_row_change_each_bring_a_pass()
    {
        var passes = 0;
        var now = DateTime.UtcNow;
        var mesh = new MeshDashboardRead("here-pc", [], ["here-pc", "far-pc"], [], [], new Dictionary<string, string?>(), [], 120, false, now, 300, false, 60, [], "");
        var model = Model(mesh: _ => mesh, presence: _ => { Interlocked.Increment(ref passes); return null; });
        model.PresenceFeed.Start();
        await Until(() => Volatile.Read(ref passes) >= 1);

        model.MeshFeed.Tick();
        await Until(() => Volatile.Read(ref passes) >= 2);
        var rev = 0L;
        Push(model.MeshUi.Replica, "far-pc", "s1", DateTime.UtcNow, ref rev);
        await Until(() => Volatile.Read(ref passes) >= 3);
        var afterRow = Volatile.Read(ref passes);
        model.MeshUi.Replica.Apply(new MeshUiState.Row(MeshUiState.OwnerScope, "expand/far-pc", "[]", false, ++rev, Guid.NewGuid(), "far-pc", null, DateTime.UtcNow));
        await Task.Delay(200);

        Assert.That(Volatile.Read(ref passes), Is.EqualTo(afterRow), "a row that isn't presence brings none");
        model.PresenceFeed.Dispose();
        Push(model.MeshUi.Replica, "far-pc", null, DateTime.UtcNow, ref rev);
        await Task.Delay(200);
        Assert.That(Volatile.Read(ref passes), Is.EqualTo(afterRow), "none once stopped");
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
        Assert.That(done(), Is.True, "timed out");
    }
}
