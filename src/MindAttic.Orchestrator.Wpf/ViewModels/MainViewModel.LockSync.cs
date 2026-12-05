using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Mesh;

namespace MindAttic.Orchestrator.Wpf.ViewModels;

public sealed partial class MainViewModel
{
    // ── Locks changed on another node repaint here (M.ORCH-T2941) ──
    // A login's lock is a login/{email}/ row of the shared UI state (M.ORCH-T2940). When one changes, by a push or a catch-up, the
    // live-lock cache is dropped and every login tab raises its tab status, so the login cards, the tree's "+ Add", the Users window
    // (which watches CanAddCli) and the tab menu's Lock/Unlock (built from IsLoginLocked as it opens) show the lock as it stands.

    private bool followingLocks;
    private int lockRepaintQueued;

    /// <summary>Starts following the shared lock rows (once, on the root).</summary>
    internal void FollowSharedLocks()
    {
        var self = Root;
        if (self.followingLocks) return;
        self.followingLocks = true;
        self.MeshUi.Replica.Changed += (_, change) => { if (IsLockKey(change.Key)) self.QueueLockRepaint(); };
    }

    /// <summary>Whether <paramref name="key"/> is a login's lock row.</summary>
    internal static bool IsLockKey(string key) =>
        key.StartsWith(MeshUiKeys.Login, StringComparison.Ordinal) && key.Split('/') is [_, var email, "lock" or "unlocked-week"] && email.Length > 0;

    /// <summary>One repaint for however many lock rows a batch changed.</summary>
    private void QueueLockRepaint()
    {
        if (Interlocked.Exchange(ref lockRepaintQueued, 1) == 1) return;
        OnUiThread(() =>
        {
            Interlocked.Exchange(ref lockRepaintQueued, 0);
            LoginLocks.InvalidateLiveCache();
            foreach (var tab in loginTabs) tab.RaiseTabStatus();
        });
    }
}
