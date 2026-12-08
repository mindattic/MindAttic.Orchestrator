using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Ui.Dashboard.Presence;

/// <summary>
/// Locks changed on another node (M.ORCH-T2941): a login's lock is a <c>login/{email}/</c> row of the shared UI state
/// (M.ORCH-T2940). When one changes, by a push or a catch-up, the live-lock cache is dropped and <see cref="LocksChanged"/> is raised
/// on the scheduler, once for however many lock rows a batch changed, so every lock surface shows the lock as it stands.
/// </summary>
public sealed class LockSyncModel(MeshUiReplica replica, IUiScheduler scheduler)
{
    private int following;
    private int repaintQueued;

    /// <summary>Raised on the scheduler after lock rows changed and the live-lock cache was dropped.</summary>
    public event EventHandler? LocksChanged;

    /// <summary>Starts following the shared lock rows; a second call does nothing.</summary>
    public void Follow()
    {
        if (Interlocked.Exchange(ref following, 1) == 1) return;
        replica.Changed += (_, change) => { if (IsLockKey(change.Key)) QueueRepaint(); };
    }

    /// <summary>Whether <paramref name="key"/> is a login's lock row.</summary>
    public static bool IsLockKey(string key) =>
        key.StartsWith(MeshUiKeys.Login, StringComparison.Ordinal) && key.Split('/') is [_, var email, "lock" or "unlocked-week"] && email.Length > 0;

    private void QueueRepaint()
    {
        if (Interlocked.Exchange(ref repaintQueued, 1) == 1) return;
        scheduler.Post(() =>
        {
            Interlocked.Exchange(ref repaintQueued, 0);
            LoginLocks.InvalidateLiveCache();
            LocksChanged?.Invoke(this, EventArgs.Empty);
        });
    }
}
