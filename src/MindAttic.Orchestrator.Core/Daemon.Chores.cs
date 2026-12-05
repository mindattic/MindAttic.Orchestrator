using MindAttic.Orchestrator.Scheduling;
using MindAttic.Orchestrator.Settings;
using Serilog.Events;

namespace MindAttic.Orchestrator;

public sealed partial class Daemon
{
    /// <summary>
    /// A slow chore run off the daemon's tick on its own task (M.ORCH-T2969): the tickets db sync, the who-works write, the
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

    private BackgroundChore? ticketsDbChore, workingChore, remindersChore, sessionTempChore;

    private BackgroundChore TicketsDbChore => ticketsDbChore ??= new("tickets db sync", (level, line) => Say(level, line));

    /// <summary>The tickets db sync's pass (null before the first), for the daemon stopping and the tests.</summary>
    internal Task? TicketsDbSyncPass => ticketsDbChore?.Pass;

    /// <summary>
    /// <see cref="SyncTicketsDbIfDue(string, DateTime, string?)"/> on its own task (M.ORCH-T2969). Allocate doesn't wait on it: its
    /// plan is built from the snapshot taken at the top of the tick, before the sync ever ran, and the sync only backs the database
    /// up and brings other machines' tickets in, which the next tick's snapshot reads. Whether a pass started.
    /// </summary>
    internal bool SyncTicketsDbInBackground(string path, string? root) =>
        TicketsDbChore.Start(() => SyncTicketsDbIfDue(path, DateTime.UtcNow, root));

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

    /// <summary>Waits out the chores still running as the daemon stops, so a sync isn't cut off mid-commit.</summary>
    private void DrainChores()
    {
        foreach (var chore in new[] { ticketsDbChore, workingChore, remindersChore, sessionTempChore, featureGateChore })
            chore?.Drain(SyncTimeout);
    }
}
