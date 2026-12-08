using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4092: two dashboard models, as two machines run them, over one shared store: what one writes to the shared UI
/// state shows in the other's slices once its follower has read the store.</summary>
[TestFixture]
public sealed class DashboardTwoNodeTests
{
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

    private DashboardModel Model(SharedStore store, string machine, MeshDashboardRead mesh)
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            { ReadMesh = _ => mesh, SyncMeshUi = replica => store.For(replica, machine) };
    }

    [Test]
    public async Task A_node_collapsed_on_one_model_is_collapsed_in_the_others_sidebar_once_its_follower_reads_the_store()
    {
        var now = DateTime.UtcNow;
        var mesh = new MeshDashboardRead("here-pc", [], ["here-pc", "far-pc"], [], [], new Dictionary<string, string?>(), [], 120, false, now, 300, false, 60, [], "");
        var store = new SharedStore();
        var (a, b) = (Model(store, "a-pc", mesh), Model(store, "b-pc", mesh));
        using var sidebar = new SidebarFeed(b);
        a.MeshFeed.Tick();
        b.MeshFeed.Tick();
        sidebar.Start();
        await a.MeshUi.Pending;
        await b.MeshUi.Pending;
        Assert.That(b.Sidebar.Slice.Machines.Single(m => m.IsThis).Expanded, Is.True, "open until a node says otherwise");

        a.Expansion.SetExpanded(new SetExpandedCommand("here-pc", null, false));
        a.MeshUi.Tick();
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        Assert.That(b.Sidebar.Slice.Machines.Single(m => m.IsThis).Expanded, Is.True, "not before the follower reads");
        b.MeshUi.Tick();

        await Until(() => !b.Sidebar.Slice.Machines.Single(m => m.IsThis).Expanded);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
        Assert.That(done(), Is.True, "timed out");
    }
}
