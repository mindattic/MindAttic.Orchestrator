using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Ui.Contract;

namespace MindAttic.SideBar.Ui.Dashboard.Joins;

/// <summary>
/// The machines waiting to join the mesh on this node's codes (M.ORCH-T4989), as UiHost publishes them at meshJoins: each pending
/// join <see cref="Enrolment.Waiting"/> lists in <see cref="Enrolment.DefaultFile"/>, as <c>orchestrator mesh approve</c> with no
/// key lists them, read as a <see cref="BackgroundPoll"/> while something listens and again after an invite, approve or refuse
/// (<see cref="MeshJoinCommands"/>). Answering one is <see cref="EnrolIssuer.Answer"/>'s, so the slice and the CLI sign the same way.
/// </summary>
public sealed class MeshJoinsModel(Func<DateTimeOffset, IReadOnlyList<PendingJoin>>? read = null) : IUiSliceSource
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashboardModel, MeshJoinsModel> Owned = [];

    /// <summary><paramref name="model"/>'s one pending-joins model; made on first use.</summary>
    public static MeshJoinsModel For(DashboardModel model) => Owned.GetValue(model, _ => new());

    private readonly Lock gate = new();
    private MeshJoinsSlice current = new([]);
    private Action? changed;
    private BackgroundPoll? poll;

    /// <summary>The clock (a test's fake one).</summary>
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>The slice as last read.</summary>
    public MeshJoinsSlice Current => Volatile.Read(ref current);

    string IUiSliceSource.StatePath => OrchestratorStatePaths.MeshJoins;

    object IUiSliceSource.Slice() => Current;

    /// <summary>Raised after the slice changed; the first listener starts the reads and the last one gone stops them.</summary>
    public event Action? Changed
    {
        add
        {
            lock (gate)
            {
                changed += value;
                poll ??= new(() => Tick());
            }
        }
        remove
        {
            lock (gate)
            {
                changed -= value;
                if (changed is not null) return;
                poll?.Dispose();
                poll = null;
            }
        }
    }

    /// <summary>Reads the waiting joins and works the slice out, raising <see cref="Changed"/> when it differs. Never throws; a
    /// read that failed keeps the last slice.</summary>
    public MeshJoinsSlice Tick()
    {
        try
        {
            var next = Of((read ?? ReadWaiting)(Clock()));
            var last = Interlocked.Exchange(ref current, next);
            if (!last.Joins.SequenceEqual(next.Joins)) changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "The machines waiting to join couldn't be read");
        }
        return Current;
    }

    /// <summary>The slice listing <paramref name="waiting"/>, soonest to lapse first.</summary>
    public static MeshJoinsSlice Of(IEnumerable<PendingJoin> waiting) =>
        new([.. waiting.OrderBy(j => j.Expires).Select(j => new PendingJoinRow(j.Id, j.NodeId, j.Machine, j.User, j.Os, j.Source,
            j.Expires.UtcDateTime.ToString("o"), j.Describe()))]);

    /// <summary>This node's waiting joins at <paramref name="now"/>; none when it keeps no join requests.</summary>
    public static IReadOnlyList<PendingJoin> ReadWaiting(DateTimeOffset now) =>
        File.Exists(Enrolment.DefaultFile) ? new Enrolment(Enrolment.DefaultFile).Waiting(now) : [];
}
