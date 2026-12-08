using System.Collections.Concurrent;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Flow;

/// <summary>
/// A process's Flow counters by edge (M.ORCH-T3907). An edge's owner takes its counter once with <see cref="Counter"/> and
/// keeps it, so the data path never looks it up; the sampler calls <see cref="Sample"/> once per rate window, and only while
/// someone watches (docs/electron/flow.md section 4).
/// </summary>
public sealed class FlowRegistry(FlowOptions options, TimeProvider? clock = null)
{
    private readonly ConcurrentDictionary<FlowEdgeId, FlowCounter> counters = new();
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    private static readonly Lazy<FlowRegistry> process = new(() =>
        new(FlowOptions.From(new JsonStore().TryLoadSettings(out var settings) ? settings : new OrchestratorSettings())));

    /// <summary>This process's registry, sampled as this machine's settings say.</summary>
    public static FlowRegistry Process => process.Value;

    public FlowOptions Options { get; } = options;

    /// <summary>The counter of <paramref name="id"/>, made the first time it is asked for.</summary>
    public FlowCounter Counter(FlowEdgeId id) => counters.GetOrAdd(id, static (key, self) => new FlowCounter(key, self.Options, self.clock), this);

    /// <summary>Drops the counter of an edge that has gone; true if there was one.</summary>
    public bool Remove(FlowEdgeId id) => counters.TryRemove(id, out _);

    public IReadOnlyList<FlowCounter> Counters => [.. counters.Values];

    /// <summary>Samples every counter (<see cref="FlowCounter.Sample"/>).</summary>
    public void Sample()
    {
        foreach (var (_, counter) in counters) counter.Sample();
    }
}
