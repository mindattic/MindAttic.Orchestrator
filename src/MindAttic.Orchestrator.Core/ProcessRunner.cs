using System.Diagnostics;
using MindAttic.Orchestrator.Platform.Processes.Windows;
using MindAttic.Orchestrator.Term;

namespace MindAttic.Orchestrator;

/// <summary>How a child process ended: its exit code, its stdout and stderr, and whether it was killed for running past its timeout.</summary>
public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    /// <summary>A run killed at its timeout before it exited: exit code -1, no output.</summary>
    public static ProcessResult Killed { get; } = new(-1, "", "", TimedOut: true);

    /// <summary>The process itself exited (its <see cref="ExitCode"/> is real); with <see cref="TimedOut"/> it's only its output
    /// that was cut short, by a pipe something it started still held (bughunt 2026-10-27).</summary>
    public bool Exited { get; init; }

    /// <summary>Why the run was ended, when it wasn't its timeout (M.ORCH-T4312): its processes held more memory than the runner's
    /// ceiling, or the memory guard ended it. Null otherwise. Such a run reads as <see cref="Killed"/> too, so a caller that only
    /// asks whether it was stopped needs no change.</summary>
    public string? StoppedFor { get; init; }
}

/// <summary>Runs a command to completion or its timeout; the daemon's seam for <c>tickets db sync</c> and <c>gh</c>.</summary>
public interface IProcessRunner
{
    /// <summary>Runs <paramref name="file"/> with <paramref name="args"/>; past <paramref name="timeout"/> the whole tree is killed and
    /// <see cref="ProcessResult.TimedOut"/> is set. A missing program throws <see cref="System.ComponentModel.Win32Exception"/>.</summary>
    ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout);

    /// <summary>As <see cref="Run(string, IReadOnlyList{string}, TimeSpan)"/>, with <paramref name="environment"/> set (a null value
    /// removes the variable) for this run only. A runner that can't set it throws rather than run without it.</summary>
    ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string?> environment) =>
        throw new NotSupportedException($"{GetType().Name} can't set a child's environment.");
}

/// <summary>
/// The real runner: no window, output captured, the process tree killed at the timeout without waiting on its pipes.
/// <para>Every run is inside its own kill-on-close <see cref="JobObject"/> (M.ORCH-T1675), so the whole tree, however its
/// processes were started, ends at the timeout and when this process dies mid-run (an abandoned run: Windows closes the job
/// with it). A job Windows refuses is done without: <c>Kill(entireProcessTree: true)</c> stays as the fallback.</para>
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    /// <summary>The default: a command's leftovers are ended at its timeout or when this process dies, and left alone once the
    /// command itself has exited (git's background maintenance, a helper it started on purpose).</summary>
    public static ProcessRunner Default { get; } = new();

    /// <summary>For builds and tests (M.ORCH-T1675): as <see cref="Default"/>, and whatever the command left running once it
    /// exited (MSBuild nodes, testhost, VBCSCompiler) is ended too, so nothing holds its files or its output pipes.</summary>
    public static ProcessRunner Contained { get; } = new() { EndLeftovers = true };

    /// <summary>Whether processes the command leaves running after it exits are ended with it.</summary>
    public bool EndLeftovers { get; init; }

    /// <summary>Private bytes the command and everything it started may hold together (M.ORCH-T4312); past it the whole tree is
    /// ended and <see cref="ProcessResult.StoppedFor"/> says how much it held. 0, the default, is no ceiling.</summary>
    public long MemoryCeilingBytes { get; init; }

    /// <summary>How often that memory is read.</summary>
    public TimeSpan MemorySampleEvery { get; init; } = TimeSpan.FromSeconds(Settings.OrchestratorSettings.DefaultMainTestsMemorySampleSeconds);

    /// <summary>Whether <see cref="EndReclaimable"/> may end this runner's commands while they run: for a suite run, which is
    /// simply made again later.</summary>
    public bool Reclaimable { get; init; }

    private sealed class Running(string name, Process process, JobObject? job)
    {
        public string Name => name;
        public Process Process => process;
        public JobObject? Job => job;
        public bool Reclaimed, Done;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Running> reclaimable = new();

    /// <summary>Ends the <see cref="Reclaimable"/> command of this process whose tree holds the most private memory, for the
    /// memory guard (<see cref="Activity.MemoryReclaim"/>); its run reports <see cref="ProcessResult.StoppedFor"/>. Returns what
    /// was ended, or null when none is running.</summary>
    public static string? EndReclaimable()
    {
        foreach (var (run, bytes) in reclaimable.Values.Select(r => (Run: r, Bytes: Activity.MemoryReclaim.TreePrivateBytes(r.Process.Id))).OrderByDescending(r => r.Bytes))
            lock (run)
            {
                if (run.Done) continue;
                run.Reclaimed = true;
                End(run.Process, run.Job);
                return $"ended the {run.Name} run (pid {run.Process.Id}, {Gb(bytes)} GB)";
            }
        return null;
    }

    private static string Gb(long bytes) => (bytes / (1024d * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    // The job first: every process in it, whoever its parent is or was. Then the tree by parent pid, the fallback for a run
    // without a job.
    private static void End(Process p, JobObject? job)
    {
        if (OperatingSystem.IsWindows()) job?.Terminate();
        // AggregateException: part of the tree couldn't be ended (protected, or exiting mid-kill); still killed as far as it goes.
        try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or AggregateException) { } // exited meanwhile
    }

    /// <summary>How long the pipes are waited on once the process exited: a held pipe won't come free by waiting out the rest of a
    /// long timeout (a test run's, say), and a finished pipe drains at once (bughunt 2026-10-27).</summary>
    public static readonly TimeSpan PipeGrace = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>Runs <paramref name="file"/> with <paramref name="args"/> in its own job, ending its tree at <paramref name="timeout"/> (see <see cref="IProcessRunner.Run"/>).</summary>
    public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout) => Run(file, args, timeout, new Dictionary<string, string?>());

    /// <inheritdoc/>
    public ProcessResult Run(string file, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string?> environment)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (name, value) in environment)
        {
            if (value is null) psi.Environment.Remove(name);
            else psi.Environment[name] = value;
        }
        // Made before the process, held to the end of the run: if this process dies first, the job closes and the tree ends.
        var job = OperatingSystem.IsWindows() ? JobObject.TryCreate(out _) : null;
        try { return Run(psi, timeout, job); }
        finally
        {
            // Closing ends what's left in the job; releasing lets it run on.
            if (OperatingSystem.IsWindows())
            {
                if (EndLeftovers) job?.Dispose();
                else job?.Release();
            }
        }
    }

    private ProcessResult Run(ProcessStartInfo psi, TimeSpan timeout, JobObject? job)
    {
        using var p = Process.Start(psi)!;
        // Joined as soon as it exists: Process can't start one inside a job, so a child it started in these first moments would
        // be outside it. One that has already exited can't join, and has nothing left to own.
        try { if (OperatingSystem.IsWindows()) job?.TryAssign(p.Handle, out _); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        var started = Stopwatch.StartNew();
        // WaitForExit throws past int.MaxValue ms (~24.8 days), which a hand-set timeout can reach (M.ORCH-T2301).
        if (timeout > MaxWait) timeout = MaxWait;
        var run = Reclaimable ? new Running($"{Path.GetFileNameWithoutExtension(psi.FileName)} {psi.ArgumentList.FirstOrDefault()}".TrimEnd(), p, job) : null;
        if (run is not null) reclaimable[p.Id] = run;
        var exited = false;
        string? stopped = null;
        try
        {
            // Waited a sample at a time when there is a ceiling to read against, else in one go.
            var sample = MemoryCeilingBytes > 0 && MemorySampleEvery > TimeSpan.Zero ? MemorySampleEvery : MaxWait;
            while (stopped is null && started.Elapsed < timeout)
            {
                var remaining = timeout - started.Elapsed;
                if (exited = p.WaitForExit(remaining < sample ? (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) : sample)) break;
                if (MemoryCeilingBytes > 0 && Activity.MemoryReclaim.TreePrivateBytes(p.Id) is var held && held > MemoryCeilingBytes)
                    stopped = $"its processes held {Gb(held)} GB, past the {Gb(MemoryCeilingBytes)} GB ceiling";
            }
        }
        finally
        {
            if (run is not null)
            {
                reclaimable.TryRemove(p.Id, out _);
                lock (run)
                {
                    run.Done = true;
                    if (run.Reclaimed) stopped ??= "the memory guard ended it to free memory";
                }
            }
        }
        if (!exited || stopped is not null)
        {
            End(p, job);
            // Not waiting on the pipes: something outside the tree may still hold them, and the caller is the daemon's loop.
            return stopped is null ? ProcessResult.Killed : ProcessResult.Killed with { StoppedFor = stopped };
        }
        // A build's or test's leftovers end here, so the pipes they inherited reach EOF and the output is whole.
        if (EndLeftovers && OperatingSystem.IsWindows()) job?.Terminate();
        // The readers end at the pipes' EOF, not at the process's exit: a grandchild that inherited them (and outlives it)
        // would hold the daemon's loop forever, so the wait for them still counts against the timeout. Output cut short
        // that way is reported as timed out, never as a success with nothing to say; marked Exited, since the process itself
        // finished. The wait is at most PipeGrace (bughunt 2026-10-27).
        var left = timeout - started.Elapsed;
        if (left > PipeGrace) left = PipeGrace;
        if (!Task.WaitAll([output, error], left > TimeSpan.Zero ? left : TimeSpan.Zero))
            return new ProcessResult(p.ExitCode, output.IsCompletedSuccessfully ? output.Result : "",
                error.IsCompletedSuccessfully ? error.Result : "", TimedOut: true) { Exited = true };
        return new ProcessResult(p.ExitCode, output.Result, error.Result, TimedOut: false) { Exited = true };
    }
}
