using MindAttic.Orchestrator.Status;
using MindAttic.Tickets.Data;

namespace MindAttic.Orchestrator.Ui.Dashboard.Plans;

/// <summary>
/// Keeps <see cref="PlansModel"/>'s Roadmap, and with it the phases slice, read in Core (M.ORCH-T4022), so a host with no WPF
/// publishes it live. <see cref="WatchAsync"/> looks at the ticket database's change version every <see cref="Every"/> and
/// reads the Roadmap again (<see cref="PlansModel.ReadRoadmap"/>) only when it moved; <see cref="Poke"/> asks for a read at once,
/// as WPF does on each ticket change heard on the app bus. Each read is applied on the dashboard's scheduler.
/// </summary>
public sealed class RoadmapWatch(PlansModel plans, IUiScheduler scheduler, string? workspaceRoot,
    Func<string?, RoadmapTree>? read = null, Func<string?, long?>? version = null)
{
    private readonly Func<string?, RoadmapTree> read = read ?? PlansModel.ReadRoadmap;
    private readonly Func<string?, long?> version = version ?? VersionOf;
    private readonly SemaphoreSlim wake = new(0);
    private int asked = 1;
    private long? seen;

    /// <summary>How often <see cref="WatchAsync"/> looks at the ticket database's change version.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Asks for a read of the Roadmap now, whether or not the change version moved. Safe from any thread.</summary>
    public void Poke()
    {
        Volatile.Write(ref asked, 1);
        if (wake.CurrentCount == 0) wake.Release();
    }

    /// <summary>Reads the Roadmap when it was asked for or the change version moved, and posts it to the plans; whether it read.
    /// Off the scheduler; throws what the read throws.</summary>
    public bool Refresh()
    {
        var now = version(workspaceRoot);
        if (Interlocked.Exchange(ref asked, 0) == 0 && now is not 0 && now == seen) return false;
        var tree = read(workspaceRoot);
        seen = now;
        scheduler.Post(() => plans.SetRoadmap(tree));
        return true;
    }

    /// <summary>Calls <see cref="Refresh"/> every <see cref="Every"/>, or sooner on a <see cref="Poke"/>, until
    /// <paramref name="cancellationToken"/> ends it; a read that fails is tried again next time.</summary>
    public async Task WatchAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try { await Task.Run(Refresh, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Volatile.Write(ref asked, 1);
                OrchestratorLog.For("Roadmap").Warning(e, "Couldn't read the roadmap");
            }
            try { await wake.WaitAsync(Every, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static long? VersionOf(string? workspaceRoot)
    {
        using var db = TicketsDb.OpenIfMigrated(workspaceRoot);
        return db?.CurrentVersion();
    }
}
