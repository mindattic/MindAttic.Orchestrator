using System.Diagnostics;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// One repeated background read of SideBar's (M.ORCH-T5539). Every poll shares its lane's one thread, which runs at
/// <see cref="ActivityTunables.SideBarPollPriority"/> (the lowest by default), so a refresh only ever takes time that input,
/// terminals, commands and CLIs leave over. A lane runs one pass at a time and sets the next one's time when it ends, so a slow
/// pass is never overlapped or queued up behind itself. The time between passes is <see cref="ActivityTunables.SideBarPoll"/>, or
/// a poll's own when that is longer, read again after every pass. A lane with no polls has no thread.
/// </summary>
public sealed class BackgroundPoll : IDisposable
{
    private static readonly Lane local = new("SideBar polls"), network = new("SideBar network polls");

    private readonly Action pass;
    private readonly Func<TimeSpan>? own;
    private readonly Lane lane;
    private long due;

    /// <summary>Runs <paramref name="pass"/> every poll interval until disposed, first at once, or after one interval with
    /// <paramref name="now"/> false. <paramref name="own"/> is this poll's own interval, used when it's the longer. A pass that waits
    /// on another machine or the Gateway sets <paramref name="overNetwork"/>, so an outage doesn't hold up the local reads.</summary>
    public BackgroundPoll(Action pass, Func<TimeSpan>? own = null, bool now = true, bool overNetwork = false)
    {
        this.pass = pass;
        this.own = own;
        lane = overNetwork ? network : local;
        due = now ? Stopwatch.GetTimestamp() : Next();
        lane.Add(this);
    }

    /// <summary>The poll interval, or <paramref name="own"/> when it's longer.</summary>
    public static TimeSpan AtLeast(TimeSpan own) => own > ActivityTunables.SideBarPoll ? own : ActivityTunables.SideBarPoll;

    /// <summary>Runs <paramref name="pass"/> as a poll until <paramref name="stop"/>; the task ends then, without throwing.</summary>
    public static async Task RunAsync(Action pass, CancellationToken stop, Func<TimeSpan>? own = null, bool now = true, bool overNetwork = false)
    {
        using var poll = new BackgroundPoll(pass, own, now, overNetwork);
        await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Makes the next pass due now: something new to read has come.</summary>
    public void Soon() => lane.Soon(this);

    /// <summary>Stops the passes; one that is running finishes.</summary>
    public void Dispose() => lane.Remove(this);

    private long Next()
    {
        var wanted = TimeSpan.Zero;
        try { wanted = own?.Invoke() ?? wanted; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { } // Settings that couldn't be read: the poll interval alone.
        return Stopwatch.GetTimestamp() + (long)(AtLeast(wanted).TotalSeconds * Stopwatch.Frequency);
    }

    private void Run()
    {
        try { pass(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "A background poll failed; contained");
        }
    }

    private sealed class Lane(string name)
    {
        private readonly object gate = new();
        private readonly List<BackgroundPoll> polls = [];
        private Thread? thread;

        public void Add(BackgroundPoll poll)
        {
            lock (gate)
            {
                polls.Add(poll);
                if (thread is null)
                {
                    thread = new(Loop) { IsBackground = true, Name = name, Priority = ActivityTunables.SideBarPollPriority };
                    thread.Start();
                }
                Monitor.Pulse(gate);
            }
        }

        public void Remove(BackgroundPoll poll)
        {
            lock (gate)
            {
                polls.Remove(poll);
                Monitor.Pulse(gate);
            }
        }

        public void Soon(BackgroundPoll poll)
        {
            lock (gate)
            {
                poll.due = Stopwatch.GetTimestamp();
                Monitor.Pulse(gate);
            }
        }

        private void Loop()
        {
            while (Take() is { } poll)
            {
                var priority = ActivityTunables.SideBarPollPriority;
                if (Thread.CurrentThread.Priority != priority) Thread.CurrentThread.Priority = priority;
                poll.Run();
                Again(poll);
            }
        }

        /// <summary>The poll due longest, waited for; null, ending the thread, once there are none.</summary>
        private BackgroundPoll? Take()
        {
            lock (gate)
                while (true)
                {
                    if (polls.MinBy(p => p.due) is not { } next)
                    {
                        thread = null;
                        return null;
                    }
                    var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), next.due);
                    if (wait <= TimeSpan.Zero)
                    {
                        next.due = long.MaxValue;
                        return next;
                    }
                    Monitor.Wait(gate, TimeSpan.FromMilliseconds(Math.Min(Math.Ceiling(wait.TotalMilliseconds), int.MaxValue)));
                }
        }

        /// <summary>Sets when <paramref name="poll"/>'s next pass is due, unless <see cref="Soon"/> did while it ran.</summary>
        private void Again(BackgroundPoll poll)
        {
            var next = poll.Next();
            lock (gate)
                if (poll.due == long.MaxValue) poll.due = next;
        }
    }
}
