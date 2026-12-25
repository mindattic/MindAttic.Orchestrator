using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

public sealed partial class Daemon
{
    /// <summary>
    /// A slow chore run off the daemon's tick on its own task (M.ORCH-T2969): the tickets db sync (<see cref="DataSync"/>'s since), the who-works write, the
    /// reminders and the ended sessions' temp pruning took a median 81 s tick between them, and allocate waited behind them.
    /// Single-flight: <see cref="Start"/> while a pass still runs starts nothing, so a chore never overlaps itself and its own
    /// interval (checked inside the work) is its cadence. A pass that throws is logged and the next one runs as usual.
    /// Started only from the tick's thread.
    /// </summary>
    internal sealed class BackgroundChore(string name, Action<LogEventLevel, string> say)
    {
        /// <summary>The pass running or last run; null before the first.</summary>
        public Task? Pass { get; private set; }

        public bool Running => Pass is { IsCompleted: false };

        /// <summary>Starts <paramref name="work"/> on a background task unless a pass is still running; whether it started.</summary>
        public bool Start(Action work)
        {
            if (Running) return false;
            Pass = Task.Run(() =>
            {
                try { work(); }
                catch (Exception ex) { say(LogEventLevel.Warning, $"{name} failed (trying again when it's next due): {ex.GetType().Name}: {ex.Message}"); }
            });
            return true;
        }

        /// <summary>Waits out a running pass, at most <paramref name="timeout"/> (the daemon stopping).</summary>
        public void Drain(TimeSpan timeout)
        {
            try { Pass?.Wait(timeout); }
            catch (AggregateException) { }
        }
    }

    private BackgroundChore? workingChore, remindersChore, sessionTempChore;

    /// <summary>Who works each ticket (<see cref="SyncWorking"/>) on its own task, for the plan of the tick that started it.</summary>
    private void SyncWorkingInBackground(string workspaceRoot, SchedulePlan plan) =>
        (workingChore ??= new("who works the tickets", (level, line) => Say(level, line))).Start(() => SyncWorking(workspaceRoot, plan));

    /// <summary>The reminders, the reminders that nag and the owner inbox on their own task: each texts through Psst.</summary>
    private void RemindInBackground(DispatchLease remindLease, Reminders.ReminderSender reminders, Snapshot snapshot, SchedulePlan plan,
        OrchestratorSettings s, string workspaceRoot) =>
        (remindersChore ??= new("reminders", (level, line) => Say(level, line))).Start(() =>
        {
            try { if (remindLease.TryAcquire()) reminders.Tick(DateTime.UtcNow); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(LogEventLevel.Warning, $"reminders: {ex.Message}"); }
            // And the reminders that nag (M.ORCH-T1934), by the same lease holder: each due one toasted, pushed and texted.
            try { if (remindLease.TryAcquire()) ReportNags(s, workspaceRoot, DateTime.UtcNow); }
            catch (Exception ex) { Say(LogEventLevel.Warning, $"reminders that nag: couldn't deliver them (retrying next minute): {ex.Message}"); }
            // The owner inbox (M.ORCH-T1689): what newly waits on the owner is texted through Psst, once per item.
            ReportInbox(snapshot, plan, s, DateTime.UtcNow);
        });

    /// <summary>The ended sessions' temp folders (<see cref="PruneSessionTempIfDue"/>) on their own task: a liveness scan and
    /// a walk of %TEMP%\claude, median 7 s, p90 32 s.</summary>
    private void PruneSessionTempInBackground(string workspaceRoot) =>
        (sessionTempChore ??= new("ended sessions' temp folders", (level, line) => Say(level, line))).Start(() => PruneSessionTempIfDue(workspaceRoot));

    /// <summary>Waits out the chores still running as the daemon stops, so none is cut off mid-write (the syncs are <see cref="DataSync.Stop"/>'s,
    /// the gates <see cref="GateRunner.Stop"/>'s).</summary>
    private void DrainChores()
    {
        foreach (var chore in new[] { workingChore, remindersChore, sessionTempChore })
            chore?.Drain(SyncTimeout);
    }
}
