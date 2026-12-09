using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Keeps a <see cref="MeshUiReplica"/> caught up with the shared UI state (M.ORCH-T3021, docs/MESH_ARCHITECTURE.md "j. Shared UI
/// state"): <see cref="Hinted"/> on a peer's <c>mesh-ui</c> poke, unless the replica already holds that revision, and
/// <see cref="Tick"/> on every timed pass, which reads whatever is above the watermark, so a node converges even when every poke
/// is lost. Each pass first sends the replica's due outbox edits (M.ORCH-T3023) and, when the store took any, pokes the peers with
/// the highest revision written (M.ORCH-T3480), so they read it now rather than at their gateway's next UI stream poll. One catch-up at a time, off the caller's thread;
/// a request during one runs one more straight after. Nothing without a mesh config; a failed read is logged once until one
/// succeeds again. With a <see cref="MeshUiLatency"/> each row another machine wrote is logged with its latency and path: a
/// catch-up a hint asked for is <c>hint</c>, any other <c>poll</c>, a row handed to <see cref="Pushed"/> <c>push</c>; a catch-up that
/// replaced the rows (first read, another epoch) is not measured, since those rows were written long before (M.ORCH-T3022).
/// Each pass also keeps a <see cref="MeshUiStreamClient"/> link open to every paired peer's UI stream (M.ORCH-T3031), whose batches
/// <see cref="Streamed"/> applies by the max-revision rule and measures as <c>push</c>; a link that drops, or a batch that leaves a
/// gap, asks for a catch-up, so the hints and the timed pass stay the fallback. The sends and reads go through
/// <see cref="SqlReplicaSync"/>; with <c>replica.sync = peer</c> there is none and the follower leaves the store alone, the outbox
/// going to the peers as HLC edits from the Gateway's <see cref="PeerReplicaSync"/> (M.ORCH-T3913). What the Gateway takes from
/// the peers it keeps in the replica's row, which this process holds its own copy of, so each pass without a store takes that
/// row in (<see cref="MeshUiReplica.Sync"/>), and every hint asks for one: a peer's edit has no store revision to compare (M.ORCH-T4154).
/// Under <c>mesh.transport mindattic</c> no stream is opened (the peers' streams are on their Tailscale URLs) and a hinted pass
/// with a store takes the kept row in as well, since the rows the Gateway took over the links' ui-sync channel are there (M.ORCH-T4472).
/// </summary>
public sealed class MeshUiFollower
{
    private static readonly Serilog.ILogger log = OrchestratorLog.For("MeshUi");
    private readonly MeshUiReplica replica;
    private readonly Func<OrchestratorSettings> settings;
    private readonly MeshUiLatency? latency;
    private readonly MeshUiStreamClient? streams;
    private readonly Func<MeshUiReplica, IReplicaSync?>? sync;
    private readonly Lock gate = new();
    private bool running, again, failing, hinted;
    private string? self;
    private Task pending = Task.CompletedTask;

    /// <param name="stream">Whether to subscribe to the peers' UI streams (on for the daemon and the dashboard).</param>
    /// <param name="sync">What each pass sends and reads through in place of the shared store (M.ORCH-T4092); null for the store.</param>
    public MeshUiFollower(MeshUiReplica replica, Func<OrchestratorSettings> settings, MeshUiLatency? latency = null, bool stream = true,
        Func<MeshUiReplica, IReplicaSync?>? sync = null)
    {
        this.replica = replica;
        this.settings = settings;
        this.latency = latency;
        this.sync = sync;
        streams = stream ? new MeshUiStreamClient(replica, Tick, Streamed) : null;
    }

    /// <summary>The links to the peers' UI streams; null when this follower doesn't stream.</summary>
    public MeshUiStreamClient? Streams => streams;

    /// <summary>The replica it keeps.</summary>
    public MeshUiReplica Replica => replica;

    /// <summary>The catch-up running or run last.</summary>
    public Task Pending { get { lock (gate) return pending; } }

    /// <summary>Whether a hint naming revision <paramref name="rev"/> of epoch <paramref name="epoch"/> is news to a replica at
    /// <paramref name="replicaWatermark"/> of <paramref name="replicaEpoch"/>: a hint without a revision always is.</summary>
    public static bool IsNews(long? rev, long? epoch, long replicaEpoch, long replicaWatermark) =>
        rev is not { } r || epoch != replicaEpoch || r > replicaWatermark;

    /// <summary>A peer wrote revision <paramref name="rev"/> of epoch <paramref name="epoch"/>: catches up unless that's held
    /// already, and always with <c>replica.sync = peer</c>.</summary>
    public void Hinted(long? rev, long? epoch)
    {
        if (IsNews(rev, epoch, replica.Epoch, replica.Watermark) || !SqlReplicaSync.UsesStore(settings())) Request(hint: true);
    }

    /// <summary>A row pushed by a peer: applied to the replica and, when it changed what is shown, measured as <c>push</c>.</summary>
    public IReadOnlyList<MeshUiReplica.Change> Pushed(MeshUiState.Row row)
    {
        var changes = replica.Apply(row);
        latency?.Record(changes, MeshUiLatency.Push, self ??= MeshConfig.Load()?.Machine);
        return changes;
    }

    /// <summary>A batch from a peer's UI stream: applied by <see cref="MeshUiStreamClient.Take"/>, the rows it changed measured as
    /// <c>push</c> (not a snapshot that replaced the rows); one that leaves a gap or can't be used asks for a catch-up.</summary>
    public MeshUiStreamClient.Route Streamed(Term.MeshUiStreamBatch batch)
    {
        var (route, changes) = MeshUiStreamClient.Take(replica, batch);
        if (route is MeshUiStreamClient.Route.Merge or MeshUiStreamClient.Route.Push)
            latency?.Record(changes, MeshUiLatency.Push, self ??= MeshConfig.Load()?.Machine);
        if (route is MeshUiStreamClient.Route.Push or MeshUiStreamClient.Route.Ignore) Tick();
        return route;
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
                var state = sync is null ? MeshUiState.For(current, config) : null;
                streams?.Sync(state is null ? [] : MeshUiStreamClient.Peers(current), settings);
                var store = sync is null ? SqlReplicaSync.For(replica, current, state) : sync(replica);
                if (store is not null || !SqlReplicaSync.UsesStore(current))
                {
                    var sent = replica.Outbox.Select(o => o.Key).ToList();
                    if (store is not null && sent.Count > 0 && store.Flush() > 0
                        && sent.Select(k => replica.Get(k)?.Rev ?? 0).Max() is var rev and >= 1)
                        MeshPoker.PokeUi(rev, replica.Epoch, settings);
                    var (epoch, watermark) = (replica.Epoch, replica.Watermark);
                    var changes = store?.CatchUp() ?? replica.Sync();
                    if (store is not null && hint && !MeshUiStreamClient.OverTailscale(current)) changes = [.. changes, .. replica.Sync()];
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
