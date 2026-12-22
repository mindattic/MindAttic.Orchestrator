using System.Collections.Concurrent;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Flow;

/// <summary>
/// A process's Flow counters by edge (M.ORCH-T3907). An edge's owner takes its counter once with <see cref="Counter"/> and
/// keeps it, so the data path never looks it up; the sampler calls <see cref="Sample"/> once per rate window, and only while
/// someone watches (docs/electron/flow.md section 4).
/// </summary>
public sealed class FlowRegistry(FlowOptions options, TimeProvider? clock = null)
{
    private readonly ConcurrentDictionary<FlowEdgeId, FlowCounter> counters = new();
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>How <see cref="Process"/> samples, from the settings; UiHost sets <see cref="FlowOptions.ForSideBar"/> before its first use.</summary>
    public static Func<OrchestratorSettings, FlowOptions> ProcessOptions { get; set; } = FlowOptions.From;

    private static readonly Lazy<FlowRegistry> process = new(() =>
        new(ProcessOptions(new JsonStore().TryLoadSettings(out var settings) ? settings : new OrchestratorSettings())));

    /// <summary>This process's registry, sampled as this machine's settings say.</summary>
    public static FlowRegistry Process => process.Value;

    public FlowOptions Options { get; } = options;

    /// <summary>Raised after an edge came or went (M.ORCH-T3948), on the thread that took or dropped its counter.</summary>
    public event Action? Changed;

    /// <summary>The counter of <paramref name="id"/>, made the first time it is asked for.</summary>
    public FlowCounter Counter(FlowEdgeId id)
    {
        if (counters.TryGetValue(id, out var counter)) return counter;
        var made = new FlowCounter(id, Options, clock);
        counter = counters.GetOrAdd(id, made);
        if (ReferenceEquals(counter, made)) Changed?.Invoke();
        return counter;
    }

    /// <summary>Drops the counter of an edge that has gone; true if there was one.</summary>
    public bool Remove(FlowEdgeId id)
    {
        if (!counters.TryRemove(id, out _)) return false;
        Changed?.Invoke();
        return true;
    }

    public IReadOnlyList<FlowCounter> Counters => [.. counters.Values];

    /// <summary>Samples every counter (<see cref="FlowCounter.Sample"/>).</summary>
    public void Sample()
    {
        foreach (var (_, counter) in counters) counter.Sample();
    }
}
