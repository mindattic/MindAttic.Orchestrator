using MindAttic.Components.Electron.Host;
using MindAttic.Orchestrator.Ui;
using MindAttic.Orchestrator.Ui.Dashboard;

namespace MindAttic.Orchestrator.UiHost;

/// <summary>
/// Publishes every registered <see cref="IUiSliceSource"/> into the kit's state store at its contract path (M.ORCH-T3646): once
/// at start, then once per burst of <see cref="IUiSliceSource.Changed"/>, gathered for <see cref="UiHostOptions.SliceCoalesceMs"/>
/// (the kit store diffs each value into a state.patch but doesn't batch), so a model raising Changed many times in a row sends
/// one patch.
/// </summary>
internal sealed class SliceAdapter(IElectronState state, IEnumerable<IUiSliceSource> sources, UiHostOptions options,
    ILogger<SliceAdapter> logger) : IHostedService
{
    private readonly List<(IUiSliceSource Source, Action Request)> attached = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var source in sources)
        {
            var run = new CoalescedRun(Later, () => Publish(source));
            Action request = run.Request;
            source.Changed += request;
            attached.Add((source, request));
            Publish(source);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var (source, request) in attached) source.Changed -= request;
        attached.Clear();
        return Task.CompletedTask;
    }

    private void Later(Action run)
    {
        if (options.SliceCoalesceMs <= 0) run();
        else _ = Task.Delay(options.SliceCoalesceMs).ContinueWith(_ => run(), TaskScheduler.Default);
    }

    private void Publish(IUiSliceSource source)
    {
        try
        {
            state.Set(source.StatePath, source.Slice());
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Slice {Path} not published", source.StatePath);
        }
    }
}
