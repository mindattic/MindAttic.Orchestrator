using MindAttic.SideBar.Foreman;
using MindAttic.SideBar.Scheduling;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using Serilog.Events;

namespace MindAttic.SideBar;

public sealed partial class Daemon
{
    /// <summary>The snapshot, plan and settings of the last tick, for the Foreman's thread (one reference, swapped whole).</summary>
    private volatile ForemanInput? foremanInput;

    /// <summary>The prompt delivery, once it has run, for why a queued prompt waits.</summary>
    private volatile Mesh.PromptQueueDelivery? promptDelivery;

    private static bool ForemanOn(OrchestratorSettings s) => ForemanModes.Normalize(s.ForemanMode) == ForemanModes.On;

    private sealed record ForemanInput(Snapshot Snapshot, SchedulePlan Plan, OrchestratorSettings Settings, string Root);

    /// <summary>
    /// The Foreman (M.ORCH-T5553), on a thread and a lease of its own so neither waits for the other: the daemon's loop runs up to
    /// minutes, and an idle CLI is looked at every <see cref="OrchestratorSettings.ForemanTickSeconds"/>. With its mode off it reads
    /// nothing and holds no lease.
    /// </summary>
    private Thread? StartForeman(ContextCycler cycler, CancellationToken cancel)
    {
        try
        {
            var thread = new Thread(() => RunForeman(cycler, cancel)) { IsBackground = true, Name = "Foreman", Priority = ThreadPriority.BelowNormal };
            thread.Start();
            return thread;
        }
        catch (Exception ex) { log.Error(ex, "Starting the Foreman failed; contained"); return null; }
    }

    /// <summary>/allocate on in a CLI for the Foreman: left as it is where it's on already, whoever turned it on.</summary>
    private static bool AllocateForForeman(ContextCycler cycler, int pid, IReadOnlyList<string> repos) =>
        CliMarks.Read(cycler.Directory, CliMarks.Allocate, out var known).ContainsKey(pid) || (known && CliMarks.SetAllocateAsForeman(cycler.Directory, pid, repos));

    private void RunForeman(ContextCycler cycler, CancellationToken cancel)
    {
        ForemanLoop? loop = null;
        // One for the thread's whole life: a review may still run when the mode changes.
        var reviews = new ForemanReview(cycler, store, Runner, () => foremanInput!.Root, line => Say(LogEventLevel.Information, line));
        DispatchLease? lease = null;
        string? failure = null, mode = null;
        var undo = false;
        var tick = OrchestratorSettings.SecondsSpan(OrchestratorSettings.DefaultForemanTickSeconds);
        while (!cancel.WaitHandle.WaitOne(tick))
            try
            {
                // The daemon's first tick hasn't planned yet.
                if (foremanInput is not { } input) continue;
                tick = OrchestratorSettings.SecondsSpan(input.Settings.ForemanTickSeconds, 1);
                var now = ForemanModes.Normalize(input.Settings.ForemanMode) ?? ForemanModes.Off;
                // On is asked again at every pass: the daemon's tick can run minutes, and switching it off counts at once. Unreadable
                // settings do nothing.
                if (now == ForemanModes.On)
                {
                    if (!store.TryLoadSettings(out var fresh)) continue;
                    now = ForemanModes.Normalize(fresh.ForemanMode) ?? ForemanModes.Off;
                }
                if (now != mode && (mode is not null || now != ForemanModes.Off)) Say(LogEventLevel.Information, $"foreman: {now}");
                // What it did while on is undone before anything else, whichever daemon had it on.
                if (now != ForemanModes.On && (undo || mode is null or ForemanModes.On) && (undo = ForemanLoop.WasOn(store)))
                {
                    mode = now;
                    lease ??= new DispatchLease(store.Directory, ForemanLoop.LeaseName, store.Db);
                    if (!lease.TryAcquire()) continue;
                    var done = ForemanHands.StandDown(MeshUi.Replica, Term.TermSessions.Enumerate().Select(t => t.Id), cycler, line => Say(LogEventLevel.Information, line));
                    MeshUi.Tick();
                    if (!done) continue;
                    ForemanLoop.SaveOff(store, DateTime.UtcNow);
                    undo = false;
                }
                if (now == ForemanModes.Off)
                {
                    if (mode != now) ForemanLoop.SaveOff(store, DateTime.UtcNow);
                    loop?.Dispose();
                    lease?.Dispose();
                    (loop, lease, mode) = (null, null, now);
                    continue;
                }
                // Switched on, it starts from the row, not from what an earlier stretch remembered.
                if (now != mode) { loop?.Dispose(); loop = null; }
                mode = now;
                lease ??= new DispatchLease(store.Directory, ForemanLoop.LeaseName, store.Db);
                if (!lease.TryAcquire()) continue;
                if (now == ForemanModes.On && loop is null) ForemanLoop.SaveOn(store, DateTime.UtcNow);
                loop ??= new ForemanLoop(cycler, store, line => Say(LogEventLevel.Information, line), hands: now == ForemanModes.On
                    ? new ForemanHands(MeshUi.Replica, store, (pid, repos) => AllocateForForeman(cycler, pid, repos), line => Say(LogEventLevel.Information, line))
                      { Waiting = session => promptDelivery?.Waiting.GetValueOrDefault(session), Flush = () => MeshUi.Tick() }
                    : null, reviews: reviews, parking: now == ForemanModes.On
                    ? new ForemanParking(cycler, store, MeshUi.Replica, () => foremanInput!.Root, line => Say(LogEventLevel.Information, line)) : null);
                loop.Tick(now, input.Snapshot, input.Plan, input.Settings, DateTime.UtcNow);
                failure = null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (ex.Message != failure) Say(LogEventLevel.Warning, $"foreman: a pass failed (trying again): {ex.Message}", ex);
                failure = ex.Message;
            }
        loop?.Dispose();
        lease?.Dispose();
    }
}
