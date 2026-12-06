namespace MindAttic.Orchestrator.Mesh;

/// <summary>
/// Runs <see cref="PromptQueueDelivery"/> in the daemon (M.ORCH-T3136): each <see cref="Poke"/> (a hosted CLI's badge changed, or
/// the daemon ticked) asks for a pass, run off the caller's thread, one at a time, a poke during a pass running another after it.
/// Only the daemon holding the <see cref="LeaseName"/> lease delivers, so a second daemon on the machine never types a prompt
/// twice. A pass that typed nothing (a CLI just turned idle and its settle time hasn't passed) is tried once more after
/// <c>recheck</c>. A failure is contained and said once, until it changes or a pass succeeds.
/// </summary>
/// <param name="holdsLease">True when this daemon holds the lease (taking it if free).</param>
/// <param name="delivery">The delivery to run, kept by the caller (it remembers when each CLI turned idle).</param>
/// <param name="recheck">How long after a pass that typed nothing to try once more.</param>
/// <param name="failed">Told a failure's message, once per distinct failure.</param>
/// <param name="delivered">Called after a pass that typed a prompt.</param>
public sealed class PromptQueuePump(Func<bool> holdsLease, Func<PromptQueueDelivery> delivery, Func<TimeSpan> recheck,
    Action<string>? failed = null, Action? delivered = null)
{
    /// <summary>The daemons' lease on delivering queued prompts.</summary>
    public const string LeaseName = "prompt-queue.lock";

    private readonly object gate = new();
    private Task pending = Task.CompletedTask;
    private bool running, again;
    private string? lastFailure;

    /// <summary>The pass running or last run.</summary>
    public Task Pending { get { lock (gate) return pending; } }

    /// <summary>Asks for a delivery pass; returns at once.</summary>
    public void Poke()
    {
        lock (gate)
        {
            if (running) { again = true; return; }
            running = true;
            pending = Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        while (true)
        {
            lock (gate) again = false;
            if (await PassAsync().ConfigureAwait(false) == 0)
            {
                await Task.Delay(Wait()).ConfigureAwait(false);
                await PassAsync().ConfigureAwait(false);
            }
            lock (gate)
            {
                if (again) continue;
                running = false;
                return;
            }
        }
    }

    /// <summary>One pass: prompts typed, or -1 without the lease or when it failed (no recheck then).</summary>
    private async Task<int> PassAsync()
    {
        string? failure = null;
        var typed = -1;
        try
        {
            if (!holdsLease()) return -1;
            typed = await delivery().TickAsync().ConfigureAwait(false);
            if (typed > 0) delivered?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex.Message; }
        if (failure is not null && failure != lastFailure) failed?.Invoke(failure);
        lastFailure = failure;
        return typed;
    }

    private TimeSpan Wait()
    {
        try { return recheck() is var wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return TimeSpan.FromSeconds(3); }
    }
}
