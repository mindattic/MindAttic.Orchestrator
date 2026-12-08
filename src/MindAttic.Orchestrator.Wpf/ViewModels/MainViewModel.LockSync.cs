using MindAttic.Orchestrator.Ui.Dashboard.Presence;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

public sealed partial class MainViewModel
{
    // ── Locks changed on another node repaint here (M.ORCH-T2941) ──
    // The dashboard's LockSyncModel follows the login/{email}/ lock rows of the shared UI state (M.ORCH-T2940) and drops the
    // live-lock cache; every login tab then raises its tab status, so the login cards, the tree's "+ Add", the Users window
    // (which watches CanAddCli) and the tab menu's Lock/Unlock (built from IsLoginLocked as it opens) show the lock as it stands.

    private bool followingLocks;

    /// <summary>Starts following the shared lock rows (once, on the root).</summary>
    internal void FollowSharedLocks()
    {
        var self = Root;
        if (self.followingLocks) return;
        self.followingLocks = true;
        dashboard.Locks.LocksChanged += (_, _) => { foreach (var tab in self.loginTabs) tab.RaiseTabStatus(); };
        dashboard.Locks.Follow();
    }

    /// <summary>Whether <paramref name="key"/> is a login's lock row.</summary>
    internal static bool IsLockKey(string key) => LockSyncModel.IsLockKey(key);
}
