using MindAttic.SideBar.Flow;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard.Flow;

/// <summary>
/// The flow.health slice (M.ORCH-T4715, docs/electron/flow.md section 5): <see cref="FlowHealth.Grade"/> of what
/// <paramref name="inputs"/> reads, on the lines <paramref name="limits"/> reads, as each node's, edge's and login's wire grade
/// and reason. <see cref="Refresh"/> raises <see cref="Changed"/> only when a grade or a reason differs; <see cref="Follow"/>
/// refreshes it on each topology and metrics change and on a timer, since a restart, a stall and a silent chat grade by time.
/// </summary>
public sealed class FlowHealthModel(Func<FlowHealthInputs> inputs, Func<FlowHealthLimits> limits) : IUiSliceSource, IDisposable
{
    private readonly Lock gate = new();
    private FlowHealthSlice current = Of(new FlowHealthReport(
        new Dictionary<string, FlowGrade>(), new Dictionary<string, FlowGrade>(), new Dictionary<string, FlowGrade>()));
    private IDisposable? timer;
    private Action? unfollow;

    /// <summary>The last grading; healthy and empty before the first.</summary>
    public FlowHealthSlice Current { get { lock (gate) return current; } }

    /// <summary>Raised after a refresh that changed a grade or a reason, on the refreshing thread.</summary>
    public event Action? Changed;

    string IUiSliceSource.StatePath => OrchestratorStatePaths.FlowHealth;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Grades the inputs now; true, and <see cref="Changed"/> raised, when the result differs from the last.</summary>
    public bool Refresh()
    {
        var next = Of(FlowHealth.Grade(inputs(), limits()));
        lock (gate)
        {
            if (Same(current, next)) return false;
            current = next;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Refreshes on every change of <paramref name="topology"/> and <paramref name="metrics"/> and once per
    /// <paramref name="every"/>, until disposed.</summary>
    public void Follow(FlowTopologyModel topology, FlowMetricsModel metrics, TimeSpan every, TimeProvider? clock = null)
    {
        void OnChanged() => Refresh();
        topology.Changed += OnChanged;
        metrics.Changed += OnChanged;
        var period = every > TimeSpan.Zero ? every : TimeSpan.FromSeconds(1);
        lock (gate)
        {
            unfollow += () =>
            {
                topology.Changed -= OnChanged;
                metrics.Changed -= OnChanged;
            };
            timer?.Dispose();
            timer = clock is null ? new BackgroundPoll(() => Refresh(), () => period, now: false) : clock.CreateTimer(_ => Refresh(), null, period, period);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            timer?.Dispose();
            timer = null;
            unfollow?.Invoke();
            unfollow = null;
        }
    }

    /// <summary>A report as the slice carries it.</summary>
    public static FlowHealthSlice Of(FlowHealthReport report) => new(FlowHealth.ToWire(report.Status),
        Entries(report.Nodes), Entries(report.Edges), Entries(report.Logins));

    private static Dictionary<string, FlowHealthEntry> Entries(IReadOnlyDictionary<string, FlowGrade> grades) =>
        grades.ToDictionary(p => p.Key, p => new FlowHealthEntry(p.Value.Wire, p.Value.Reason), StringComparer.Ordinal);

    private static bool Same(FlowHealthSlice a, FlowHealthSlice b) =>
        a.Status == b.Status && Same(a.Nodes, b.Nodes) && Same(a.Edges, b.Edges) && Same(a.Logins, b.Logins);

    private static bool Same(IReadOnlyDictionary<string, FlowHealthEntry> a, IReadOnlyDictionary<string, FlowHealthEntry> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && other == p.Value);
}
