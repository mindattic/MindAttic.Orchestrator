using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

/// <summary>
/// The machine's housekeeping (M.ORCH-T4996), on its own timer and the machine-care lease, so none of it is a step of the pacing
/// tick: the RAM guard's and the disk floor's judgments, machine health, the drives, the SQL Server memory cap and keeper, the
/// pagefile check, the disk watch and self-cleanup, the temp and extraction pruning, the resource-ledger sweep, the health probes,
/// lines and rows, and what an agent costs. What it read is published once, as <see cref="MachineCareReadings"/>.
/// <para>Every <see cref="OrchestratorSettings.MachineCareSeconds"/> the timer's thread starts each job that is due, on a task of its
/// own and never twice at once. It reads and writes nothing itself (even the settings, the lease and the publishing are jobs), so a
/// job that hangs holds up only itself: it is said, and its reading goes stale instead of passing for a good one.</para>
/// <para>Only the lease holder does the chores a second daemon would repeat. What guards the machine doesn't wait for the lease,
/// which is a row in the very SQL Server the keeper brings back and a full disk stops: those jobs run in every daemon.</para>
/// </summary>
public sealed partial class MachineCare : IDisposable
{
    /// <summary>The lease of the chores one daemon does for the machine.</summary>
    public const string LeaseName = "machine-care.lock";

    /// <summary>One job: what it does, how often, and how its runs went.</summary>
    internal sealed class Job(string name, Action<OrchestratorSettings> work, Func<OrchestratorSettings, double>? everySeconds = null)
    {
        public string Name => name;
        public Action<OrchestratorSettings> Work => work;

        /// <summary>Seconds from one start to the next; null runs it at every look.</summary>
        public Func<OrchestratorSettings, double>? EverySeconds => everySeconds;

        /// <summary>Whether only the lease holder runs it.</summary>
        public bool Leased { get; init; }

        /// <summary>Whether it runs before the settings have been read, on the defaults.</summary>
        public bool WithoutSettings { get; init; }

        /// <summary>Whether a stopping daemon waits for its run to end.</summary>
        public bool Drained { get; init; }

        public Task? Run;
        public DateTime? StartedUtc;
        public volatile bool StuckSaid;

        private volatile CareState state = new(name, null, null, null, false);

        /// <summary>How it stands, replaced whole so any thread reads it as one.</summary>
        public CareState State { get => state; set => state = value; }
    }

    private static readonly OrchestratorSettings Defaults = new();

    private readonly JsonStore store;
    private readonly Action<LogEventLevel, string> say;
    private readonly Action<string, string, bool> alert;
    private readonly DispatchLease lease;
    private readonly object leaseGate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly ManualResetEventSlim judged = new(false);
    private IReadOnlyList<Job> jobs = [];
    private volatile OrchestratorSettings? settings;
    private volatile bool owned;
    private volatile string? workspaceRoot;
    private Thread? thread;
    private bool released;

    /// <param name="store">Where the settings, the lease and the readings are kept.</param>
    /// <param name="say">Logs a line.</param>
    /// <param name="alert">Alerts the owner: title, message, urgent.</param>
    public MachineCare(JsonStore store, Action<LogEventLevel, string> say, Action<string, string, bool> alert)
    {
        (this.store, this.say, this.alert) = (store, say, alert);
        lease = new(store.Directory, LeaseName, store.Db);
    }

    /// <summary>The workspace whose sessions and worktrees the cleanups judge by; the daemon sets it when it changes.</summary>
    public string? WorkspaceRoot { get => workspaceRoot; set => workspaceRoot = value; }

    /// <summary>The app bus hub: whose health history the lines are learned from, and which the links probe times; null without one.</summary>
    internal Status.AppBusHub? Hub { get; init; }

    /// <summary>How many subagents run on this machine now, for <see cref="LearnAgentCost"/>.</summary>
    internal Func<int> Subagents { get; init; } = () => 0;

    /// <summary>Whether this is the machine's own daemon process (<see cref="Setup.DaemonHost"/>), not one run inside a CLI: only that
    /// one keeps the health rows, which name this process, and prunes its exe's old unpacked builds.</summary>
    internal bool Hosted { get; init; }

    /// <summary>Starts the timer's thread.</summary>
    public void Start()
    {
        if (thread is not null) return;
        jobs = Jobs();
        thread = new Thread(Loop) { IsBackground = true, Name = "MachineCare", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    /// <summary>Whether the RAM guard and the disk floor have each been judged once: until then the repo gates are handed nothing.</summary>
    public bool Judged => judged.IsSet;

    /// <summary>Waits, at most one <see cref="OrchestratorSettings.MachineCareSeconds"/>, until the RAM guard and the disk floor have
    /// each been judged once (<see cref="Judged"/>). Whether both were.</summary>
    public bool WaitUntilJudged() => judged.Wait(Every(settings ?? Defaults));

    private static TimeSpan Every(OrchestratorSettings s) => OrchestratorSettings.SecondsSpan(Math.Min(s.MachineCareSeconds, 86_400), 1);

    private void Loop()
    {
        while (!stop.IsCancellationRequested)
        {
            try { Look(jobs, DateTime.UtcNow); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { say(LogEventLevel.Warning, $"machine care: a look failed (trying again): {ex.Message}"); }
            WaitHandle.WaitAny([stop.Token.WaitHandle, wake], Every(settings ?? Defaults));
        }
    }

    /// <summary>One look: starts every one of <paramref name="due"/> that is due, and says each that has run too long. Never waits.</summary>
    internal void Look(IReadOnlyList<Job> due, DateTime nowUtc)
    {
        var s = settings;
        foreach (var job in due)
        {
            if (job.Run is { IsCompleted: false })
            {
                if (job.StuckSaid || nowUtc - job.StartedUtc < StuckAfter(s ?? Defaults)) continue;
                job.StuckSaid = true;
                say(LogEventLevel.Warning, $"machine care: {job.Name} is still running after {(nowUtc - job.StartedUtc)?.TotalMinutes:0} minutes; the other jobs go on without it");
                continue;
            }
            if ((s is null && !job.WithoutSettings) || (job.Leased && !owned)) continue;
            var with = s ?? Defaults;
            if (job.EverySeconds is { } every && job.StartedUtc is { } last && nowUtc >= last && nowUtc - last < OrchestratorSettings.SecondsSpan(every(with))) continue;
            job.StartedUtc = nowUtc;
            job.State = job.State with { RunningSinceUtc = nowUtc };
            job.Run = Task.Run(() => RunJob(job, with, nowUtc));
        }
    }

    private static TimeSpan StuckAfter(OrchestratorSettings s) => OrchestratorSettings.SecondsSpan(s.MachineCareStuckMinutes * 60, 1);

    /// <summary>One run of <paramref name="job"/>: what it throws is kept, and said once until it changes or the job works again.</summary>
    private void RunJob(Job job, OrchestratorSettings s, DateTime startedUtc)
    {
        string? error = null;
        try { job.Work(s); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            if (error != job.State.Error) say(LogEventLevel.Warning, $"{job.Name} failed (trying again when it's next due): {error}");
        }
        if (job.StuckSaid) say(LogEventLevel.Information, $"machine care: {job.Name} ended after {(DateTime.UtcNow - startedUtc).TotalMinutes:0} minutes");
        job.StuckSaid = false;
        job.State = new(job.Name, error is null ? DateTime.UtcNow : job.State.OkUtc, null, error, false);
    }

    /// <summary>Reads the settings (the last good ones stay while they can't be read) and asks for the lease. The first settings and
    /// a lease just taken bring the next look at once.</summary>
    private void ReadSettings()
    {
        var read = store.TryLoadSettings(out var s);
        if (read)
        {
            var first = settings is null;
            settings = s;
            if (first) wake.Set();
        }
        bool mine;
        lock (leaseGate) mine = !released && lease.TryAcquire();
        var taken = mine && !owned;
        owned = mine;
        if (taken) wake.Set();
        if (!read) throw new InvalidOperationException("the settings couldn't be read; going by the last ones that could");
    }

    /// <summary>Publishes what the jobs last read: to this process, and as the lease holder to the state row other processes read.</summary>
    private void Publish(OrchestratorSettings s)
    {
        var now = DateTime.UtcNow;
        var readings = new MachineCareReadings(Environment.ProcessId, now, OrchestratorSettings.SecondsSpan(s.MachineCareStaleSeconds, 1).TotalSeconds)
        {
            Ram = ram, Volumes = volumes, Memory = memory, DiskHold = diskHold, Health = health,
            Cares = [.. jobs.Select(j => j.State is { RunningSinceUtc: { } since } running && now - since >= StuckAfter(s) ? running with { Stuck = true } : j.State)],
        };
        MachineCareReadings.Latest = readings;
        if (owned) readings.Save(store.Db);
    }

    /// <summary>Ends the timer and waits, at most <paramref name="timeout"/> together, for the runs that mustn't be cut off.</summary>
    public void Stop(TimeSpan timeout)
    {
        stop.Cancel();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        thread?.Join(timeout);
        foreach (var run in jobs.Where(j => j.Drained).Select(j => j.Run))
            run?.Wait(timeout > clock.Elapsed ? timeout - clock.Elapsed : TimeSpan.Zero);
    }

    public void Dispose()
    {
        stop.Cancel();
        lock (leaseGate)
        {
            released = true;
            lease.Dispose();
        }
    }
}
