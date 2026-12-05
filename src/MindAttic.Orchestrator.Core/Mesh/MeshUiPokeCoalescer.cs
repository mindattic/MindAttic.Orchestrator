namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Gathers the shared UI state's revisions into one hint (M.ORCH-T3021, docs/MESH_ARCHITECTURE.md "j. Shared UI state"): the first
/// <see cref="Offer"/> starts a wait (<c>MeshUiPokeCoalesceMs</c>), every offer during it only raises the revision kept, and when
/// the wait ends the highest revision of the newest epoch is sent once. An offer while a send runs starts the next round. Never
/// throws to its caller: a failed wait or send is handed to <c>failed</c> and the next offer starts afresh.
/// </summary>
public sealed class MeshUiPokeCoalescer(Func<Task> wait, Func<long, long, Task> send, Action<Exception>? failed = null)
{
    private readonly Lock gate = new();
    private long rev, epoch = -1;
    private bool scheduled;
    private Task pending = Task.CompletedTask;

    /// <summary>The round started last; done once its hint went (or failed).</summary>
    public Task Pending { get { lock (gate) return pending; } }

    /// <summary>Says revision <paramref name="newRev"/> of restore epoch <paramref name="newEpoch"/> was written here.</summary>
    public void Offer(long newRev, long newEpoch)
    {
        lock (gate)
        {
            if (newEpoch > epoch || (newEpoch == epoch && newRev > rev)) (rev, epoch) = (newRev, newEpoch);
            if (scheduled) return;
            scheduled = true;
            pending = Task.Run(RoundAsync);
        }
    }

    private async Task RoundAsync()
    {
        long sendRev, sendEpoch;
        try { await wait().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failed?.Invoke(ex); }
        lock (gate)
        {
            (sendRev, sendEpoch) = (rev, epoch);
            (rev, epoch, scheduled) = (0, -1, false);
        }
        try { await send(sendRev, sendEpoch).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failed?.Invoke(ex); }
    }
}
