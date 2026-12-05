using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Wpf.ViewModels;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2941: the lock surfaces repaint for a login's lock rows, and only for them.</summary>
public sealed class LockSyncTests
{
    [Test]
    public void Only_a_logins_lock_rows_repaint_the_lock_surfaces()
    {
        Assert.That(MainViewModel.IsLockKey(MeshUiKeys.LoginLock("ohleo199@mindattic.com")), Is.True);
        Assert.That(MainViewModel.IsLockKey(MeshUiKeys.LoginUnlockedWeek("ohleo199@mindattic.com")), Is.True);
        Assert.That(MainViewModel.IsLockKey(MeshUiKeys.SidebarExpandNode("omni")), Is.False);
        Assert.That(MainViewModel.IsLockKey(MeshUiKeys.TabField("s1", "name")), Is.False);
    }
}
