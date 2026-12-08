namespace MindAttic.Orchestrator.Ui.Dashboard;

/// <summary>
/// The scheduler for a dashboard with no UI thread (UiHost, tests; M.ORCH-T3679): work runs on the thread pool one item at a time
/// in the order posted, so the model sees the same one-at-a-time order a dispatcher gives. A throwing item is logged and the queue
/// goes on. Idle work is plain work here: there is no input or rendering to yield to.
/// </summary>
public sealed class ThreadPoolUiScheduler : IUiScheduler
{
    private readonly Lock gate = new();
    private readonly Queue<Action> queue = new();
    private bool draining;

    /// <inheritdoc/>
    public void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (gate)
        {
            queue.Enqueue(work);
            if (draining) return;
            draining = true;
        }
        ThreadPool.UnsafeQueueUserWorkItem(_ => Drain(), null);
    }

    /// <inheritdoc/>
    public void PostIdle(Action work) => Post(work);

    private void Drain()
    {
        while (true)
        {
            Action next;
            lock (gate)
            {
                if (!queue.TryDequeue(out next!))
                {
                    draining = false;
                    return;
                }
            }
            try { next(); }
            catch (Exception ex) { OrchestratorLog.For("Dashboard").Error(ex, "Posted dashboard work failed; contained"); }
        }
    }
}
