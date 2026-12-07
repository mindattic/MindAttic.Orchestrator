namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>Runs an action once for a burst of requests (M.ORCH-T3557): the first request posts it, and every later one before
/// it starts is absorbed; a request made once it has started posts it again, so none is lost. Safe from any thread.</summary>
public sealed class CoalescedRun(Action<Action> post, Action run)
{
    private int queued;

    /// <summary>Asks for a run; posts one unless one is already waiting.</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref queued, 1) == 0) post(Run);
    }

    private void Run()
    {
        Volatile.Write(ref queued, 0);
        run();
    }
}
