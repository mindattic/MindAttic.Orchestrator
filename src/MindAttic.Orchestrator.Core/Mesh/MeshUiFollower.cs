using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Keeps a <see cref="MeshUiReplica"/> caught up with the shared UI state (M.ORCH-T3021, docs/MESH_ARCHITECTURE.md "j. Shared UI
/// state"): <see cref="Hinted"/> on a peer's <c>mesh-ui</c> poke, unless the replica already holds that revision, and
/// <see cref="Tick"/> on every timed pass, which reads whatever is above the watermark, so a node converges even when every poke
/// is lost. Each pass first sends the replica's due outbox edits (M.ORCH-T3023). One catch-up at a time, off the caller's thread;
/// a request during one runs one more straight after. Nothing without a mesh config; a failed read is logged once until one
/// succeeds again. With a <see cref="MeshUiLatency"/> each row another machine wrote is logged with its latency and path: a
/// catch-up a hint asked for is <c>hint</c>, any other <c>poll</c>, a row handed to <see cref="Pushed"/> <c>push</c>; a catch-up that
/// replaced the rows (first read, another epoch) is not measured, since those rows were written long before (M.ORCH-T3022).
/// </summary>
public sealed class MeshUiFollower(MeshUiReplica replica, Func<OrchestratorSettings> settings, MeshUiLatency? latency = null)
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshUi");
    private readonly Lock gate = new();
    private bool running, again, failing, hinted;
    private string? self;
    private Task pending = Task.CompletedTask;

    /// <summary>The replica it keeps.</summary>
    public MeshUiReplica Replica => replica;

    /// <summary>The catch-up running or run last.</summary>
    public Task Pending { get { lock (gate) return pending; } }

    /// <summary>Whether a hint naming revision <paramref name="rev"/> of epoch <paramref name="epoch"/> is news to a replica at
    /// <paramref name="replicaWatermark"/> of <paramref name="replicaEpoch"/>: a hint without a revision always is.</summary>
    public static bool IsNews(long? rev, long? epoch, long replicaEpoch, long replicaWatermark) =>
        rev is not { } r || epoch != replicaEpoch || r > replicaWatermark;

    /// <summary>A peer wrote revision <paramref name="rev"/> of epoch <paramref name="epoch"/>: catches up unless that's held already.</summary>
    public void Hinted(long? rev, long? epoch)
    {
        if (IsNews(rev, epoch, replica.Epoch, replica.Watermark)) Request(hint: true);
    }

    /// <summary>A row pushed by a peer: applied to the replica and, when it changed what is shown, measured as <c>push</c>.</summary>
    public IReadOnlyList<MeshUiReplica.Change> Pushed(MeshUiState.Row row)
    {
        var changes = replica.Apply(row);
        latency?.Record(changes, MeshUiLatency.Push, self ??= MeshConfig.Load()?.Machine);
        return changes;
    }

    /// <summary>The timed pass: reads every row above the watermark (nothing when the store's revision isn't higher).</summary>
    public void Tick() => Request();

    private void Request(bool hint = false)
    {
        lock (gate)
        {
            hinted |= hint;
            if (running) { again = true; return; }
            running = true;
            pending = Task.Run(Run);
        }
    }

    private void Run()
    {
        while (true)
        {
            bool hint;
            lock (gate) (again, hint, hinted) = (false, hinted, false);
            try
            {
                var current = settings();
                var config = MeshConfig.Load();
                if (MeshUiState.For(current, config) is { } state)
                {
                    replica.Flush(state, current);
                    var (epoch, watermark) = (replica.Epoch, replica.Watermark);
                    var changes = replica.CatchUp(state);
                    self = config?.Machine ?? self;
                    if (latency is not null && watermark > 0 && replica.Epoch == epoch)
                        latency.Record(changes, hint ? MeshUiLatency.Hint : MeshUiLatency.Poll, self);
                }
                failing = false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!failing) log.Information("Couldn't read the shared UI state: {Message:l}", ex.Message);
                failing = true;
            }
            lock (gate)
            {
                if (again) continue;
                running = false;
                return;
            }
        }
    }
}
