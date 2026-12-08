using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using MindAttic.Orchestrator.Ui.Dashboard.Tabs;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4100, M.ORCH-T4103: two dashboard models, as two machines run them, over one shared store: a tab reordered
/// or recoloured on one is laid out and painted the same in the other's tabs slice once its follower has read the store.</summary>
[TestFixture]
public sealed class TabsTwoNodeTests
{
    private const string Bob = "bob@example.com";
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    /// <summary>The shared store both replicas send to and read from: one epoch, last writer wins.</summary>
    private sealed class SharedStore
    {
        private const long Epoch = 1;
        private readonly Dictionary<string, MeshUiState.Row> rows = new(StringComparer.Ordinal);
        private long rev;

        public IReplicaSync For(MeshUiReplica replica, string machine) => new Sync(this, replica, machine);

        private MeshUiState.Result Write(MeshUiReplica.Op op, string by)
        {
            lock (rows)
            {
                var row = new MeshUiState.Row(MeshUiState.OwnerScope, op.Key, op.Deleted ? null : op.Value, op.Deleted, ++rev, op.OpId, by, null, DateTime.UtcNow);
                rows[op.Key] = row;
                return new(MeshUiState.Status.Applied, row.Rev, row);
            }
        }

        private MeshUiState.Batch Since(long epoch, long watermark)
        {
            lock (rows)
                return epoch != Epoch || watermark == 0 ? new(Epoch, 0, rev, [.. rows.Values])
                    : new(Epoch, watermark, rev, [.. rows.Values.Where(r => r.Rev > watermark)]);
        }

        private sealed class Sync(SharedStore store, MeshUiReplica replica, string machine) : IReplicaSync
        {
            public int Flush() => replica.Flush(op => store.Write(op, machine), 0, 0, storeEpoch: static () => Epoch);

            public IReadOnlyList<MeshUiReplica.Change> CatchUp() => replica.Apply(store.Since(replica.Epoch, replica.Watermark));
        }
    }

    /// <summary>A model on <paramref name="machine"/> whose tabs pass reads <paramref name="tabs"/> under Bob's login.</summary>
    private DashboardModel Model(SharedStore store, string machine, DateTime now, params TabEntry[] tabs)
    {
        var dir = temps.New();
        var mesh = new MeshDashboardRead("here-pc", [], ["a-pc", "b-pc"], [], [], new Dictionary<string, string?>(), [], 120, false, now, 300, false, 60, [], "");
        var model = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
        {
            ReadMesh = _ => mesh, ReadLoginCards = _ => null, SyncMeshUi = replica => store.For(replica, machine),
            ReadTabs = (_, _) => [new LoginTabs(Bob, tabs)],
        };
        model.TabsFeed.HereGateway = () => machine;
        return model;
    }

    private static TabEntry Own(string id) => new(id, TabKind.Terminal, id, TabState.Idle, null, "");

    /// <summary>A CLI of machine a-pc as another machine lists it.</summary>
    private static TabEntry OfA(string id) => Own(TeamWall.KeyOf("a-pc", id)) with { Node = "a-pc" };

    private static string[] Ids(DashboardModel model) => [.. model.Tabs.TabsFor(Bob).Select(t => t.Id)];

    [Test]
    public async Task A_tab_reordered_on_one_model_is_reordered_in_the_others_tabs_slice_once_its_follower_reads_the_store()
    {
        var now = DateTime.UtcNow;
        var store = new SharedStore();
        var cards = UiHostLoginCardsTests.Fixture(now);
        var a = Model(store, "a-pc", now, Own("t1"), Own("t2"), Own("t3"));
        var b = Model(store, "b-pc", now, OfA("t1"), OfA("t2"), OfA("t3"));
        using var aTabs = a.TabsFeed;
        using var bTabs = b.TabsFeed;
        a.MeshFeed.Tick();
        b.MeshFeed.Tick();
        aTabs.Start();
        bTabs.Start();
        aTabs.Pass(cards, now);
        bTabs.Pass(cards, now);
        await a.MeshUi.Pending;
        await b.MeshUi.Pending;
        Assert.That(Ids(b), Is.EqualTo(new[] { "a-pc/t1", "a-pc/t2", "a-pc/t3" }));

        Assert.That((await a.Commands.InvokeAsync(ReorderTabCommand.Name, new ReorderTabCommand("t3", Before: "t1"))).Ok, Is.True);
        Assert.That(Ids(a), Is.EqualTo(new[] { "t3", "t1", "t2" }));
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        Assert.That(Ids(b), Is.EqualTo(new[] { "a-pc/t1", "a-pc/t2", "a-pc/t3" }), "not before the follower reads");
        b.MeshUi.Tick();
        await Until(() => Ids(b).SequenceEqual(["a-pc/t3", "a-pc/t1", "a-pc/t2"]));

        aTabs.Pass(cards, now);
        bTabs.Pass(cards, now);
        Assert.That(Ids(a), Is.EqualTo(new[] { "t3", "t1", "t2" }), "the next pass keeps the shared order over the order they started in");
        Assert.That(Ids(b), Is.EqualTo(new[] { "a-pc/t3", "a-pc/t1", "a-pc/t2" }));

        Assert.That((await a.Commands.InvokeAsync(ReorderTabCommand.Name, new ReorderTabCommand("t1", After: "t2"))).Ok, Is.True);
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        b.MeshUi.Tick();
        await Until(() => Ids(b).SequenceEqual(["a-pc/t3", "a-pc/t2", "a-pc/t1"]));
    }

    /// <summary>M.ORCH-T4103: a tab's own colour is its shared row's on every node, and its login's again once that row is cleared.</summary>
    [Test]
    public async Task A_tab_colour_set_on_one_model_is_on_the_others_tab_once_its_follower_reads_the_store()
    {
        var now = DateTime.UtcNow;
        var store = new SharedStore();
        var cards = UiHostLoginCardsTests.Fixture(now);
        var a = Model(store, "a-pc", now, Own("t1"), Own("t2"));
        var b = Model(store, "b-pc", now, OfA("t1"), OfA("t2"));
        using var aTabs = a.TabsFeed;
        using var bTabs = b.TabsFeed;
        a.MeshFeed.Tick();
        b.MeshFeed.Tick();
        aTabs.Start();
        bTabs.Start();
        aTabs.Pass(cards, now);
        bTabs.Pass(cards, now);
        await a.MeshUi.Pending;
        await b.MeshUi.Pending;
        string? OnB() => b.Tabs.Get("a-pc/t2")?.Color;

        Assert.That(TabActions.Recolor(a, "t2", "#c62828"), Is.True);
        Assert.That(TabActions.Recolor(a, "t2", "#C62828"), Is.False, "the colour it has");
        Assert.That(TabActions.Recolor(a, "gone", "#c62828"), Is.False);
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        Assert.That(OnB(), Is.Null, "not before the follower reads");
        b.MeshUi.Tick();
        await Until(() => OnB() == "#C62828");
        Assert.That(b.Tabs.Get("a-pc/t1")?.Color, Is.Null, "a tab with no shared row keeps its login's");

        aTabs.Pass(cards, now);
        bTabs.Pass(cards, now);
        Assert.That(a.Tabs.Get("t2")?.Color, Is.EqualTo("#C62828"), "the next pass keeps the shared colour");
        Assert.That(OnB(), Is.EqualTo("#C62828"));

        Assert.That(TabActions.Recolor(a, "t2", null), Is.True);
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        b.MeshUi.Tick();
        await Until(() => OnB() is null);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
        Assert.That(done(), Is.True, "timed out");
    }
}
