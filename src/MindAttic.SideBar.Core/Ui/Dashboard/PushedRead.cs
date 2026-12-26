using System.Diagnostics;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Status;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Ui.Dashboard;

/// <summary>
/// One feed's read, run when it's told and never on a timer (M.ORCH-T5727): at its start, when one of its topics is signalled
/// (<see cref="PushedTopics"/>) and on <see cref="Soon"/>. Signals within <see cref="ActivityTunables.SideBarPushGather"/> make one read,
/// and one that comes during the read makes one more. Every read shares its lane's one thread, at
/// <see cref="ActivityTunables.SideBarPollPriority"/>, so two reads of one feed never overlap; with nothing signalled the thread sleeps.
/// </summary>
public sealed class PushedRead : IDisposable
{
    private static readonly Lane local = new("SideBar reads"), network = new("SideBar network reads");

    private readonly PushedTopics topics;
    private readonly Action read;
    private readonly Lane lane;
    private long due = Stopwatch.GetTimestamp();

    /// <summary>Runs <paramref name="read"/> at once, then each time one of <paramref name="follows"/> (<see cref="ChangeBus"/> topics or
    /// <see cref="PushedTopics.Unnumbered"/> kinds) is signalled on <paramref name="topics"/>, until disposed. A read that waits on another
    /// machine or the Gateway sets <paramref name="overNetwork"/>, so an outage doesn't hold up the local reads.</summary>
    public PushedRead(PushedTopics topics, Action read, IEnumerable<string> follows, bool overNetwork = false)
    {
        this.topics = topics;
        this.read = read;
        lane = overNetwork ? network : local;
        topics.Add(this, follows); // Before the first read, so a change during it is read again.
        lane.Add(this);
    }

    /// <summary>Makes the next read due now, gathering nothing.</summary>
    public void Soon() => lane.Due(this, TimeSpan.Zero);

    /// <summary>Stops the reads; one that is running finishes.</summary>
    public void Dispose()
    {
        topics.Remove(this);
        lane.Remove(this);
    }

    /// <summary>One of its topics changed: a read once the gathering time is over, unless one is due sooner.</summary>
    internal void Signal() => lane.Due(this, ActivityTunables.SideBarPushGather);

    private void Run()
    {
        try { read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OrchestratorLog.For("Dashboard").Warning(ex, "A pushed read failed; contained");
        }
    }

    private sealed class Lane(string name)
    {
        private readonly object gate = new();
        private readonly List<PushedRead> reads = [];
        private Thread? thread;

        public void Add(PushedRead read)
        {
            lock (gate)
            {
                reads.Add(read);
                if (thread is null)
                {
                    thread = new(Loop) { IsBackground = true, Name = name, Priority = ActivityTunables.SideBarPollPriority };
                    thread.Start();
                }
                Monitor.Pulse(gate);
            }
        }

        public void Remove(PushedRead read)
        {
            lock (gate)
            {
                reads.Remove(read);
                Monitor.Pulse(gate);
            }
        }

        /// <summary>Makes <paramref name="read"/> due after <paramref name="wait"/>, unless it's due sooner already.</summary>
        public void Due(PushedRead read, TimeSpan wait)
        {
            var at = Stopwatch.GetTimestamp() + (long)(wait.TotalSeconds * Stopwatch.Frequency);
            lock (gate)
            {
                if (at >= read.due) return;
                read.due = at;
                Monitor.Pulse(gate);
            }
        }

        private void Loop()
        {
            while (Take() is { } read)
            {
                var priority = ActivityTunables.SideBarPollPriority;
                if (Thread.CurrentThread.Priority != priority) Thread.CurrentThread.Priority = priority;
                read.Run();
            }
        }

        /// <summary>The read due longest, waited for and no longer due; null, ending the thread, once there are none.</summary>
        private PushedRead? Take()
        {
            lock (gate)
                while (true)
                {
                    if (reads.MinBy(r => r.due) is not { } next)
                    {
                        thread = null;
                        return null;
                    }
                    if (next.due == long.MaxValue)
                    {
                        Monitor.Wait(gate);
                        continue;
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
    }
}

/// <summary>
/// The topics a dashboard's <see cref="PushedRead"/>s follow (M.ORCH-T5727), signalled by the daemon's stream and by what this process
/// publishes itself, daemon or not. It keeps the last number seen of each machine's topics, so of the notices the daemon hands over again on
/// a reconnect only the newer ones signal, and another epoch, whose daemon can't say what changed before it, signals every read.
/// </summary>
public sealed class PushedTopics
{
    /// <summary>The bus kinds no <c>changed</c> notice numbers, each a topic of its own name: signalled as they come, and on every
    /// connect, since nothing says whether one was missed.</summary>
    public static IReadOnlyList<string> Unnumbered { get; } = [AppBus.AgentState, AppBus.Activity, MeshPokeBus.Kind];

    private readonly object gate = new();
    private readonly Dictionary<string, List<PushedRead>> followers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Epoch, Dictionary<string, long> Seqs)> seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Signals every read that follows <paramref name="topic"/>.</summary>
    public void Signal(string topic)
    {
        PushedRead[] reads;
        lock (gate) reads = followers.TryGetValue(ChangeBus.TopicOf(topic), out var follow) ? [.. follow] : [];
        foreach (var read in reads) read.Signal();
    }

    /// <summary>A <c>changed</c> notice from the stream: signals its topic, or every read when its machine's epoch is another one than
    /// before; one no newer than the last seen signals nothing.</summary>
    public void Take(ChangeNotice notice)
    {
        var topic = ChangeBus.TopicOf(notice.Topic);
        var machine = notice.Machine.Trim();
        var restarted = false;
        lock (gate)
        {
            if (!seen.TryGetValue(machine, out var last) || last.Epoch != notice.Epoch)
            {
                restarted = last.Epoch is not null;
                seen[machine] = last = (notice.Epoch, new(StringComparer.Ordinal));
            }
            if (last.Seqs.TryGetValue(topic, out var seq) && notice.Seq <= seq) return;
            last.Seqs[topic] = notice.Seq;
        }
        if (restarted) SignalAll();
        else Signal(topic);
    }

    /// <summary>The stream came up or went down.</summary>
    public void Connected(bool up)
    {
        if (!up) return;
        foreach (var kind in Unnumbered) Signal(kind);
    }

    /// <summary>This process is sending <paramref name="envelope"/> to the daemon (<see cref="StatusInbox.Sending"/>): its topic is signalled
    /// without waiting for the daemon to send it back.</summary>
    internal void Sending(StatusEnvelope envelope)
    {
        if (envelope.Kind != AppBus.Changed) Signal(envelope.Kind);
        else if (envelope.PayloadAs<ChangeNotice>() is { } notice) Signal(notice.Topic);
    }

    internal void Add(PushedRead read, IEnumerable<string> topics)
    {
        lock (gate)
            foreach (var topic in topics.Select(ChangeBus.TopicOf).Distinct(StringComparer.Ordinal))
            {
                if (!followers.TryGetValue(topic, out var follow)) followers[topic] = follow = [];
                follow.Add(read);
            }
    }

    internal void Remove(PushedRead read)
    {
        lock (gate)
            foreach (var follow in followers.Values) follow.Remove(read);
    }

    private void SignalAll()
    {
        PushedRead[] reads;
        lock (gate) reads = [.. followers.Values.SelectMany(f => f).Distinct()];
        foreach (var read in reads) read.Signal();
    }
}
