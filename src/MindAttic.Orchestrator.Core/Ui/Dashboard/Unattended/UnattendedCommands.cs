using MindAttic.Orchestrator.Budget;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Ui.Dashboard.Unattended;

/// <summary>Pause all: the master /allocate switch off, and with <paramref name="LockLogins"/> every login listed locked by hand.</summary>
public sealed record PauseAllCommand(bool LockLogins = false)
{
    public const string Name = "cmd.unattended.pauseAll";
}

/// <summary>Resume all: the master /allocate switch on, and the locks a pause all set lifted (no other lock).</summary>
public sealed record ResumeAllCommand
{
    public const string Name = "cmd.unattended.resumeAll";
}

/// <summary>
/// The unattended page's bulk switches (M.ORCH-T3876): the existing master /allocate switch and login locks, applied to every
/// login at once. No cutoff, pace rule or billing changes here, and the API key is never locked or chosen (LoginLocks refuses it).
/// </summary>
public static class UnattendedCommands
{
    /// <summary>Who a pause all's locks are by, so a resume all lifts those and no other.</summary>
    public const string PausedBy = "unattended pause all";

    /// <summary>Declares and handles pause all and resume all on <paramref name="commands"/> over <paramref name="store"/> and
    /// <paramref name="model"/>'s logins; each answers whether anything changed.</summary>
    public static void Add(DashboardCommands commands, JsonStore store, UnattendedModel model)
    {
        commands.Declare<PauseAllCommand, bool>(PauseAllCommand.Name, "the Unattended page's Pause all (Electron)");
        commands.Handle<PauseAllCommand, bool>(PauseAllCommand.Name, p => PauseAll(store, model.Tick(), p.LockLogins, DateTime.UtcNow));
        commands.Declare<ResumeAllCommand, bool>(ResumeAllCommand.Name, "the Unattended page's Resume all (Electron)");
        commands.Handle<ResumeAllCommand, bool>(ResumeAllCommand.Name, _ => ResumeAll(store, DateTime.UtcNow));
    }

    /// <summary>Turns the master /allocate switch off and, with <paramref name="lockLogins"/>, locks each of
    /// <paramref name="slice"/>'s logins not locked already.</summary>
    public static bool PauseAll(JsonStore store, UnattendedSlice slice, bool lockLogins, DateTime nowUtc)
    {
        var changed = SetAllocate(store, false);
        if (lockLogins)
            foreach (var login in slice.Logins.Where(l => l.State != UnattendedState.Locked))
                changed |= LoginLocks.Lock(store, login.Email, login.Name, LoginLocks.ReasonManual, PausedBy, null, nowUtc) is not null;
        return changed;
    }

    /// <summary>Turns the master /allocate switch on and lifts every lock a pause all set.</summary>
    public static bool ResumeAll(JsonStore store, DateTime nowUtc)
    {
        var changed = SetAllocate(store, true);
        foreach (var held in LoginLocks.Load(store).Where(l => l.By == PausedBy).ToList())
            changed |= LoginLocks.Unlock(store, held.Email, held.Name, PausedBy, nowUtc) is not null;
        return changed;
    }

    private static bool SetAllocate(JsonStore store, bool on)
    {
        if (store.TryLoadSettings(out var s) && s.Allocate == on) return false;
        store.UpdateSettings(x => x with { Allocate = on });
        return true;
    }
}
