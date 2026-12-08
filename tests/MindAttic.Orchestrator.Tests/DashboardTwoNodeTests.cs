using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Sessions;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using MindAttic.Orchestrator.Ui.Dashboard.Logins;
using MindAttic.Orchestrator.Ui.Dashboard.Presence;
using MindAttic.Orchestrator.Ui.Dashboard.Sidebar;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4092, M.ORCH-T4137: two dashboard models, as two machines run them, over one shared store: what one writes to the shared UI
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

    private DashboardModel Model(SharedStore store, string machine, MeshDashboardRead mesh, LoginCardsRead? cards = null)
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            { ReadMesh = _ => mesh, ReadLoginCards = _ => cards, SyncMeshUi = replica => store.For(replica, machine) };
    }

    [Test]
    public async Task A_node_collapsed_on_one_model_is_collapsed_in_the_others_sidebar_once_its_follower_reads_the_store()
    {
        var now = DateTime.UtcNow;
        var mesh = TwoNodes(now);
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

    /// <summary>M.ORCH-T4137: a login's colour is its shared row's on every node, and its own again once that row is cleared.</summary>
    [Test]
    public async Task A_login_colour_set_on_one_model_is_on_the_others_login_card_once_its_follower_reads_the_store()
    {
        var now = DateTime.UtcNow;
        var store = new SharedStore();
        var cards = UiHostLoginCardsTests.Fixture(now);
        var (a, b) = (Model(store, "a-pc", TwoNodes(now), cards), Model(store, "b-pc", TwoNodes(now), cards));
        using var logins = b.LoginsFeed;
        a.MeshFeed.Tick();
        b.MeshFeed.Tick();
        logins.Start();
        await a.MeshUi.Pending;
        await b.MeshUi.Pending;
        string? Bob() => b.Logins.Logins.FirstOrDefault(c => c.Email == "bob@example.com")?.Color;
        await Until(() => Bob() == "#445566");

        a.MeshUi.Replica.Edit(SharedColors.LoginKey("bob@example.com"), SharedColors.ValueOf("#c62828"));
        a.MeshUi.Tick();
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        Assert.That(Bob(), Is.EqualTo("#445566"), "not before the follower reads");
        b.MeshUi.Tick();
        await Until(() => Bob() == "#C62828");
        Assert.That(b.Logins.Logins.Single(c => c.Email == "ann@example.com").Color, Is.EqualTo("#112233"), "a login with no shared row keeps its own");

        a.MeshUi.Replica.Edit(SharedColors.LoginKey("bob@example.com"), SharedColors.ValueOf(null));
        a.MeshUi.Tick();
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        b.MeshUi.Tick();
        await Until(() => Bob() == LoginLook.OwnColor("bob@example.com"));
    }

    /// <summary>M.ORCH-T4137: what another node has on screen marks that CLI in this model's presence slice.</summary>
    [Test]
    public async Task A_presence_row_written_on_one_model_marks_the_cli_in_the_others_presence_slice_once_its_follower_reads_the_store()
    {
        var now = DateTime.UtcNow;
        var store = new SharedStore();
        var (a, b) = (Model(store, "a-pc", TwoNodes(now)), Model(store, "b-pc", TwoNodes(now)));
        using var presence = b.PresenceFeed;
        a.MeshFeed.Tick();
        b.MeshFeed.Tick();
        presence.Start();
        await a.MeshUi.Pending;
        await b.MeshUi.Pending;

        Assert.That(new MeshPresence.Publisher(a.MeshUi.Replica, "far-pc").Publish("cli-1", ["cli-1"], false, DateTime.UtcNow, 120), Is.True);
        a.MeshUi.Tick();
        await Until(() => a.MeshUi.Replica.Outbox.Count == 0);
        Assert.That(b.Presence.Source.Value.Viewers, Is.Empty, "not before the follower reads");
        b.MeshUi.Tick();

        await Until(() => b.Presence.Source.Value.Viewers.TryGetValue("cli-1", out var marks) && marks.Single().Machine == "far-pc");
    }

    /// <summary>M.ORCH-T4154: with <c>replica.sync = peer</c> the model has no store to read; what the Gateway took from a peer is in
    /// the kept row, and a <c>mesh-ui</c> hint takes that row in, whatever revision it names.</summary>
    [Test]
    public async Task With_peer_sync_a_hint_shows_the_edit_the_gateway_kept()
    {
        var mesh = TwoNodes(DateTime.UtcNow);
        var dir = temps.New();
        var b = new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            { ReadMesh = _ => mesh, SyncMeshUi = static _ => null };
        b.Store.SaveSettings(new OrchestratorSettings { MeshUiReplicaSync = ReplicaSyncChoice.Peer });
        using var sidebar = new SidebarFeed(b);
        b.MeshFeed.Tick();
        sidebar.Start();
        await b.MeshUi.Pending;
        Assert.That(b.Sidebar.Slice.Machines.Single(m => m.IsThis).Expanded, Is.True, "open until a node says otherwise");

        var gateway = new MeshUiReplica(b.Store);
        Assert.That(gateway.Apply(new PeerEdit(MeshUiKeys.SidebarExpandNode("here-pc"), "false", 0, "a-pc", new Hlc(1, 0, "a-pc"), Guid.NewGuid(), DateTime.UtcNow)), Is.True);
        Assert.That(b.Sidebar.Slice.Machines.Single(m => m.IsThis).Expanded, Is.True, "not before the hint");

        var replica = b.MeshUi.Replica;
        b.Bus.Dispatch(StatusEnvelope.Of(MeshPokeBus.UiKind,
            new MeshPokeEvent { What = MeshPokeBus.Ui, From = "a-pc", Rev = replica.Watermark, Epoch = replica.Epoch }, MeshPokeBus.Version));

        await Until(() => !b.Sidebar.Slice.Machines.Single(m => m.IsThis).Expanded);
    }

    private static MeshDashboardRead TwoNodes(DateTime now) =>
        new("here-pc", [], ["here-pc", "far-pc"], [], [], new Dictionary<string, string?>(), [], 120, false, now, 300, false, 60, [], "");

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
        Assert.That(done(), Is.True, "timed out");
    }
}
