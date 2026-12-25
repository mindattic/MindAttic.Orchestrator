using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

/// <summary>
/// The repo gates (M.ORCH-T4995), on one thread and one lease, so none of them is a step of the pacing tick: the main-line suites,
/// the milestone checks, the feature gate, the release gate, the branch builds and merges, and the audit. What each does is in
/// GateRunner.Gates.cs.
/// <para>A pass runs every interval (the daemon's own refresh interval) and gives each gate one step, on a
/// thread of the step's own; a gate whose last step still runs gets none, so no gate overlaps itself. The pass waits for each step
/// before the next gate's, as the gates read what the others run; the milestone checks and the audit, which can take
/// many minutes, aren't waited for. A step that throws is said and the next gate still runs.</para>
/// <para>Only the holder of <see cref="LeaseName"/> starts anything (<see cref="MayStart"/>, asked again as each suite or build
/// starts). A step still running after <see cref="HungAfter"/> is taken for hung: the lease is let go for a while so another
/// daemon can take it. A daemon that stops with a suite or build in flight keeps the lease until that ends, so the next one
/// never starts a second in the same worktree.</para>
/// </summary>
public sealed partial class GateRunner : IDisposable
{
    /// <summary>The gates' lease. It keeps the name the main-line suites' lease had, so a daemon from before M.ORCH-T4995 that
    /// still holds that one and this runner never both start a suite.</summary>
    public const string LeaseName = "mainline-tests.lock";

    /// <summary>What a pass works from: the daemon's last snapshot and its options.</summary>
    public sealed record Input(Snapshot Snapshot, OrchestratorOptions Options);

    /// <summary>One gate and its last step. <see cref="Waited"/> is whether a pass waits for it before the next gate's.</summary>
    internal sealed class Lane(string name, bool waited)
    {
        public string Name { get; } = name;
        public bool Waited { get; } = waited;

        /// <summary>What the gate has running, read at the end of each step, on the step's own thread.</summary>
        public Func<string?> Doing { get; init; } = () => null;

        public Task? Step { get; set; }
        public bool Running => Step is { IsCompleted: false };

        /// <summary>Whether the step running now outlasted its wait, so the other gates go on beside it.</summary>
        public bool Late { get => late && Running; set => late = value; }
        private volatile bool late;

        /// <summary>When the running step, or the lease let go for it, was last looked at as hung.</summary>
        public DateTime HungSinceUtc { get; set; }

        /// <summary>The last step as the status row says it; swapped whole.</summary>
        public GateRunnerStatus.Gate Last { get => Volatile.Read(ref last); set => Volatile.Write(ref last, value); }
        private GateRunnerStatus.Gate last = new(name, null, null, null, null);
    }

    private readonly Serilog.ILogger log = OrchestratorLog.For("GateRunner");
    private readonly JsonStore store;
    private readonly Action<LogEventLevel, string, Exception?> say;
    private readonly TimeSpan interval;
    private readonly DispatchLease lease;
    private readonly object leaseGate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly AutoResetEvent offered = new(false);
    private readonly HashSet<Task> inFlight = []; // the suites and builds running, under leaseGate
    private volatile Input? input;
    private Thread? thread;
    private bool letGo, released, stopped; // the first two under leaseGate
    private DateTime asideUntilUtc;

    /// <summary>A test's <see cref="StepWait"/>, and its <see cref="StopWait"/>; null reads the settings.</summary>
    internal TimeSpan? StepWaitOverride { get; init; }
    internal TimeSpan? StopWaitOverride { get; init; }

    /// <summary>How long a pass waits for one gate's step before the other gates go on without it.</summary>
    private TimeSpan StepWait => StepWaitOverride ?? OrchestratorSettings.SecondsSpan(current.GateStepWaitSeconds, 1);

    /// <summary>How long a step may run before it's taken for hung and the lease is let go.</summary>
    internal TimeSpan HungAfter => OrchestratorSettings.SecondsSpan(current.GateHungMinutes * 60, 60);

    /// <summary>How long stopping waits for the steps under way, as the daemon's other chores are waited for.</summary>
    private TimeSpan StopWait => StopWaitOverride ?? OrchestratorSettings.SecondsSpan(current.SyncTimeoutSeconds, 1);

    /// <summary>Raises an alert to the owner, through the daemon's one sender (<see cref="Reminders.OwnerMessages"/>): its title and text.</summary>
    internal Action<string, string>? Alert { get; init; }

    /// <summary>Hands over the tick's snapshot; the first one starts the first pass.</summary>
    public void Offer(Input latest)
    {
        var first = input is null;
        input = latest;
        if (first) offered.Set();
    }

    /// <summary>Starts the runner's thread.</summary>
    public void Start()
    {
        if (thread is not null) return;
        var t = new Thread(Loop) { IsBackground = true, Name = "GateRunner", Priority = ThreadPriority.BelowNormal };
        t.Start();
        thread = t;
    }

    private void Loop()
    {
        while (true)
        {
            WaitHandle.WaitAny([stop.Token.WaitHandle, offered], interval);
            if (stop.IsCancellationRequested) return;
            if (input is not { } now) continue; // the daemon's first tick hasn't planned yet
            try
            {
                // Read afresh, not the tick's: a gate switched off counts at once, however long a tick runs. Unreadable settings
                // start nothing.
                if (store.TryLoadSettings(out var s)) Pass(now, s);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { say(LogEventLevel.Warning, $"gates: a pass failed (trying again): {ex.Message}", ex); }
        }
    }

    /// <summary>Whether this runner may start a gate's work now: it holds the lease (taking it if it's free), isn't stopping and
    /// isn't letting the lease go. From any thread.</summary>
    internal bool MayStart()
    {
        lock (leaseGate) return !released && !letGo && !stop.IsCancellationRequested && DateTime.UtcNow >= asideUntilUtc && lease.TryAcquire();
    }

    /// <summary>
    /// Gives <paramref name="lane"/> one step on a thread of its own, unless its last still runs or the runner is stopping, and
    /// waits for it (<see cref="StepWait"/> at most) when the lane is a waited one. Whether a step started.
    /// </summary>
    internal bool Step(Lane lane, Action work)
    {
        if (stop.IsCancellationRequested || lane.Running) return false;
        var started = DateTime.UtcNow;
        var before = lane.Last;
        lane.Late = false;
        lane.HungSinceUtc = started;
        lane.Last = before with { StartedUtc = started, EndedUtc = null };
        lane.Step = Task.Factory.StartNew(() =>
        {
            string? error = null, doing = before.Doing;
            try
            {
                work();
                doing = lane.Doing();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ex.Message;
                if (before.Error != error)
                    say(LogEventLevel.Warning, $"{lane.Name} failed (trying again at the next pass): {ex.GetType().Name}: {ex.Message}", ex);
            }
            var ended = DateTime.UtcNow;
            lane.Last = new(lane.Name, started, ended, doing, error);
            if (ended - started >= Daemon.TickTimer.SlowTick)
                say(LogEventLevel.Information, $"gates: {lane.Name} took {(ended - started).TotalSeconds:0}s, off the pacing tick", null);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (!lane.Waited) return true;
        try
        {
            if (!lane.Step.Wait(StepWait, stop.Token))
            {
                lane.Late = true;
                say(LogEventLevel.Warning, $"gates: {lane.Name} still runs after {StepWait.TotalSeconds:0}s; the others go on without it", null);
                SaveStatus();
            }
        }
        catch (OperationCanceledException) { } // stopping: Stop waits for the step
        return true;
    }

    /// <summary>
    /// Where every gate's suite, build or merge goes: its own long-running task, started only by the lease's holder and counted
    /// until it ends. Under the lease's lock, so the lease can't be let go between the check and the start. A step that outlived
    /// its lease throws here, starting nothing.
    /// </summary>
    internal Task<T> Spawn<T>(Func<T> work)
    {
        lock (leaseGate)
        {
            stop.Token.ThrowIfCancellationRequested();
            if (!MayStart()) throw new InvalidOperationException("the gates' lease isn't this daemon's any more, so nothing was started");
            var task = new Task<T>(work, TaskCreationOptions.LongRunning);
            inFlight.Add(task);
            _ = task.ContinueWith(t => { lock (leaseGate) inFlight.Remove(t); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            task.Start(TaskScheduler.Default);
            return task;
        }
    }

    /// <summary>
    /// Lets the lease go once a gate's step has run past <see cref="HungAfter"/>, and leaves it alone for three intervals, so a
    /// daemon waiting for it takes it; with none waiting this one takes it back and the other gates go on. The hung gate gets no
    /// step until its last ends, and could start nothing after its lease went (<see cref="Spawn"/>). A suite or build in flight is
    /// waited for first, with nothing new started meanwhile.
    /// </summary>
    internal void LetGoIfHung(DateTime nowUtc)
    {
        foreach (var lane in lanes.Where(l => l.Running && nowUtc - l.HungSinceUtc >= HungAfter))
        {
            lane.HungSinceUtc = nowUtc;
            say(LogEventLevel.Error, $"gates: {lane.Name} has run since {lane.Last.StartedUtc:u} and looks hung; letting the gates' lease go for a while so another daemon can run them", null);
            lock (leaseGate) letGo = true;
        }
        lock (leaseGate)
        {
            if (!letGo || inFlight.Count > 0) return;
            letGo = false;
            asideUntilUtc = nowUtc + interval * 3;
            lease.Dispose();
        }
    }

    private void SaveStatus()
    {
        int count;
        lock (leaseGate)
        {
            if (!lease.IsHeld) return;
            count = inFlight.Count;
        }
        try { new GateRunnerStatus(Environment.ProcessId, DateTime.UtcNow, count, [.. lanes.Select(l => l.Last)]).Save(store.Db); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Debug(ex, "Couldn't keep the gates' status"); }
    }

    /// <summary>Ends the thread and waits at most <see cref="StopWait"/> in all for the steps under way; a suite or build in flight isn't
    /// waited for.</summary>
    public void Stop()
    {
        if (stopped) return; // waited for, and said, once
        stopped = true;
        stop.Cancel();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        thread?.Join(StopWait);
        var left = StopWait - clock.Elapsed;
        if (!Task.WaitAll([.. Steps()], left > TimeSpan.Zero ? left : TimeSpan.Zero))
            say(LogEventLevel.Warning, $"gates: {string.Join(", ", lanes.Where(l => l.Running).Select(l => l.Name))} still ran {StopWait.TotalSeconds:0}s after the daemon was told to stop; left", null);
    }

    private IEnumerable<Task> Steps() => lanes.Select(l => l.Step).OfType<Task>().Where(t => !t.IsCompleted);

    /// <summary>Stops, then lets the lease go: at once when nothing runs, else once the suites and builds in flight have ended (each
    /// has its own time limit) and the steps have too, or are taken for hung. The process ending lets it go as well.</summary>
    public void Dispose()
    {
        Stop();
        Task[] runs, steps;
        lock (leaseGate)
        {
            if (released) return;
            released = true;
            runs = [.. inFlight];
            steps = [.. Steps()];
        }
        if (runs.Length + steps.Length == 0) { lease.Dispose(); return; }
        var ends = Task.WhenAll([.. runs, Task.WhenAny(Task.WhenAll(steps), Task.Delay(HungAfter))]);
        _ = ends.ContinueWith(_ => { lock (leaseGate) lease.Dispose(); }, TaskScheduler.Default);
    }
}
