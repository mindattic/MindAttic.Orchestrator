using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Status;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T4097: a peer's <c>mesh-ui</c> hint on the daemon's stream reaches the dashboard model's follower, which catches
/// its replica up at once when the hint names a revision above its watermark.</summary>
[TestFixture]
public sealed class DashboardMeshUiHintTests
{
    private readonly TempDirs temps = new();

    [TearDown]
    public void TearDown() => temps.DeleteAll();

    private sealed class CountingSync : IReplicaSync
    {
        public int CatchUps;

        public int Flush() => 0;

        public IReadOnlyList<MeshUiReplica.Change> CatchUp()
        {
            Interlocked.Increment(ref CatchUps);
            return [];
        }
    }

    private DashboardModel Model(CountingSync sync)
    {
        var dir = temps.New();
        return new DashboardModel(new ThreadPoolUiScheduler(), new JsonStore(Path.Combine(dir, "store")), new OrchestratorOptions { WorkspaceRoot = dir })
            { ReadMesh = static _ => null, SyncMeshUi = _ => sync };
    }

    private static StatusEnvelope Hint(long rev, long epoch) =>
        StatusEnvelope.Of(MeshPokeBus.UiKind, new MeshPokeEvent { What = MeshPokeBus.Ui, From = "far-pc", Rev = rev, Epoch = epoch }, MeshPokeBus.Version);

    [Test]
    public async Task A_hint_above_the_watermark_asks_for_a_catch_up()
    {
        var sync = new CountingSync();
        var model = Model(sync);
        var replica = model.MeshUi.Replica;

        model.Bus.Dispatch(Hint(replica.Watermark + 1, replica.Epoch));
        await model.MeshUi.Pending;

        Assert.That(sync.CatchUps, Is.EqualTo(1));
    }

    [Test]
    public async Task A_hint_the_replica_already_holds_asks_for_nothing()
    {
        var sync = new CountingSync();
        var model = Model(sync);
        var replica = model.MeshUi.Replica;

        model.Bus.Dispatch(Hint(replica.Watermark, replica.Epoch));
        await model.MeshUi.Pending;

        Assert.That(sync.CatchUps, Is.Zero);
    }

    [Test]
    public async Task A_hint_from_another_epoch_asks_for_a_catch_up()
    {
        var sync = new CountingSync();
        var model = Model(sync);
        var replica = model.MeshUi.Replica;

        model.Bus.Dispatch(Hint(1, replica.Epoch + 1));
        await model.MeshUi.Pending;

        Assert.That(sync.CatchUps, Is.EqualTo(1));
    }
}
