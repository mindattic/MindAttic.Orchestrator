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

/// <summary>Turns /allocate on or off in open CLIs, as a typed /allocate -target does: those of <paramref name="SessionIds"/>,
/// with <paramref name="Target"/> "others" every CLI but those, with "all" every one. Only a person's click sends it.</summary>
public sealed record SetAllocateCommand(IReadOnlyList<string>? SessionIds = null, string? Target = null, bool On = false)
{
    public const string Name = "cmd.allocate.set";

    public const string Others = "others";

    public const string All = "all";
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
        commands.Declare<SetAllocateCommand, int>(SetAllocateCommand.Name, "a CLI's /allocate switch, and all or the others (/allocate -target)", AllocateProblems);
        commands.Handle<SetAllocateCommand, int>(SetAllocateCommand.Name, (p, ct) => Task.Run(() =>
        {
            var marks = new MindAttic.Orchestrator.Sessions.ContextCycler().Directory;
            return SetAllocate(Pick(model.Tick(), p), p.On, (pid, repos) => MindAttic.Orchestrator.Sessions.CliMarks.SetAllocate(marks, pid, repos));
        }, ct));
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

    /// <summary>Why <paramref name="p"/> names no CLI: a target that isn't others or all, or neither a target nor a session.</summary>
    public static IEnumerable<string> AllocateProblems(SetAllocateCommand p)
    {
        if (p.Target is not (null or SetAllocateCommand.Others or SetAllocateCommand.All)) yield return $"Not a target: \"{p.Target}\" (others or all).";
        else if (p.Target is null && p.SessionIds is not { Count: > 0 }) yield return "Name the CLIs by session, or target others or all.";
    }

    /// <summary>The open CLIs of <paramref name="slice"/> that <paramref name="p"/> names, one per process.</summary>
    public static IReadOnlyList<UnattendedCli> Pick(UnattendedSlice slice, SetAllocateCommand p)
    {
        var named = new HashSet<string>(p.SessionIds ?? [], StringComparer.OrdinalIgnoreCase);
        return [.. slice.Logins.SelectMany(l => l.Clis).Concat(slice.Unplaced).DistinctBy(c => c.Pid).Where(c => p.Target switch
        {
            SetAllocateCommand.All => true,
            SetAllocateCommand.Others => !named.Contains(c.SessionId),
            _ => named.Contains(c.SessionId),
        })];
    }

    /// <summary>The repos /allocate on leaves <paramref name="cli"/> working, as the gate's set_allocate_one counts them: the ones
    /// it has, less "*", and its own; null when its repo isn't known, so there is nothing to turn on.</summary>
    public static IReadOnlyList<string>? ReposOn(UnattendedCli cli) =>
        string.IsNullOrWhiteSpace(cli.Repo) ? null
            : [.. cli.AllocateRepos.Where(r => r != "*" && !r.Equals(cli.Repo, StringComparison.OrdinalIgnoreCase)), cli.Repo];

    /// <summary>Turns /allocate <paramref name="on"/> or off in each of <paramref name="clis"/> through <paramref name="set"/>
    /// (a process id and its repos, none for off); how many changed. One whose repo isn't known is not turned on, and one that
    /// is already so is left.</summary>
    public static int SetAllocate(IReadOnlyList<UnattendedCli> clis, bool on, Func<int, IReadOnlyList<string>?, bool> set)
    {
        var changed = 0;
        foreach (var cli in clis)
        {
            var repos = on ? ReposOn(cli) : null;
            if (on ? repos is null || (cli.Allocate && repos.SequenceEqual(cli.AllocateRepos, StringComparer.OrdinalIgnoreCase)) : !cli.Allocate) continue;
            if (set(cli.Pid, repos)) changed++;
        }
        return changed;
    }

    private static bool SetAllocate(JsonStore store, bool on)
    {
        if (store.TryLoadSettings(out var s) && s.Allocate == on) return false;
        store.UpdateSettings(x => x with { Allocate = on });
        return true;
    }
}
