namespace MindAttic.SideBar;

public sealed partial class Daemon
{
    /// <summary>Why the daemon's own heavy work (a main-line suite, a branch build) may not start now, or null: the memory guard
    /// past ok, or the disk under its floor (M.ORCH-T1679), as <see cref="MachineCare"/> last had them judged. Neither stops one
    /// that's running.</summary>
    internal static string? MachineHeld() =>
        Activity.NodeAdmission.Last is { Level: > Activity.MemoryLevel.Ok } m ? $"RAM is low ({m.Reading.Describe()})"
        : Activity.DiskGuard.Shared.Last?.Short;
}
