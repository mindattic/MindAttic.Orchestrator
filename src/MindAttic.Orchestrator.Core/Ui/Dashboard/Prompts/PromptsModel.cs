using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Prompts;

/// <summary>
/// Every CLI's prompt queue at once, as a host publishes them at the prompts slice (M.ORCH-T3772): <see cref="Slice"/> reads the
/// <c>queue/</c> rows of the shared UI replica, and <see cref="Changed"/> is raised through the scheduler whenever one of them
/// changes on any node. One CLI's own queue, its moves and edits are <see cref="PromptQueueModel"/>.
/// </summary>
public sealed class PromptsModel : IUiSliceSource, IDisposable
{
    private readonly MeshUiReplica replica;
    private readonly IUiScheduler scheduler;
    private bool disposed;

    /// <summary>Follows every queue in <paramref name="replica"/>, raising <see cref="Changed"/> through <paramref name="scheduler"/>.</summary>
    public PromptsModel(MeshUiReplica replica, IUiScheduler scheduler)
    {
        this.replica = replica ?? throw new ArgumentNullException(nameof(replica));
        this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        replica.Changed += OnChanged;
    }

    /// <summary>Raised, on the scheduler, after any CLI's queue changed.</summary>
    public event Action? Changed;

    /// <inheritdoc />
    public string StatePath => Contract.OrchestratorStatePaths.Prompts;

    /// <summary>Every queue with anything in it, by session id, each in delivery order.</summary>
    public PromptsSlice Slice()
    {
        var rows = replica.Rows;
        var sessions = rows.Where(r => !r.Value.Deleted && r.Key.StartsWith(MeshUiKeys.Queue, StringComparison.Ordinal))
            .Select(r => r.Key[MeshUiKeys.Queue.Length..])
            .Where(rest => rest.IndexOf('/') > 0)
            .Select(rest => rest[..rest.IndexOf('/')])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        return new([.. sessions.Select(id => (Id: id, Items: PromptQueue.Items(rows, id)))
            .Where(q => q.Items.Count > 0)
            .Select(q => new PromptQueueState(q.Id, q.Items, PromptQueueModel.CountTextOf(q.Items.Count)))]);
    }

    object IUiSliceSource.Slice() => Slice();

    private void OnChanged(object? sender, MeshUiReplica.Change change)
    {
        if (!disposed && change.Key.StartsWith(MeshUiKeys.Queue, StringComparison.Ordinal)) scheduler.Post(Raise);
    }

    private void Raise()
    {
        if (!disposed) Changed?.Invoke();
    }

    /// <summary>Stops following the replica.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        replica.Changed -= OnChanged;
    }
}
