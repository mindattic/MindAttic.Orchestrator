using System.Diagnostics;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

/// <summary>
/// Cuts one long stretch of UI-thread work into turns no longer than <paramref name="budget"/> (M.ORCH-T3013): the work calls
/// <see cref="Check"/> between its steps, and once the budget is spent that ends the turn through <paramref name="yield"/>, so
/// keys typed meanwhile go first. A tab's apply that took 231ms in one turn kept a CLI's typing waiting that long; sliced, input
/// waits a frame at most. The label given to <see cref="Doing"/> is lifted while the turn is given up and put back after, so a
/// stall in someone else's turn isn't blamed on this work.
/// </summary>
internal sealed class UiSlices(TimeSpan budget, Func<Task> yield, Func<TimeSpan>? clock = null, Func<string, IDisposable>? doing = null)
{
    private static readonly long Origin = Stopwatch.GetTimestamp();
    private readonly Func<TimeSpan> now = clock ?? Elapsed;
    private TimeSpan since = (clock ?? Elapsed)();
    private string? label;
    private IDisposable? scope;

    /// <summary>The time spent given up to other work so far, which the caller's own timing leaves out.</summary>
    public TimeSpan Waited { get; private set; }

    /// <summary>How many turns have been given up so far.</summary>
    public int Yields { get; private set; }

    /// <summary>Names the work until the result is disposed, for the stall probe, kept across the turns given up.</summary>
    public IDisposable Doing(string what)
    {
        scope?.Dispose();
        label = what;
        scope = doing?.Invoke(what);
        return new End(this);
    }

    /// <summary>Gives the rest of this turn up, whatever is left of the budget, and starts a new one.</summary>
    public async Task Yield()
    {
        var from = now();
        var resume = label;
        scope?.Dispose();
        scope = null;
        await yield();
        Yields++;
        var at = now();
        Waited += at - from;
        since = at;
        if (resume is not null && label == resume) scope = doing?.Invoke(resume);
    }

    /// <summary>Gives the turn up only if its budget is spent.</summary>
    public Task Check() => now() - since >= budget ? Yield() : Task.CompletedTask;

    private static TimeSpan Elapsed() => Stopwatch.GetElapsedTime(Origin);

    private sealed class End(UiSlices slices) : IDisposable
    {
        public void Dispose()
        {
            slices.scope?.Dispose();
            slices.scope = null;
            slices.label = null;
        }
    }
}
