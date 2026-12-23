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

    private sealed record ForemanInput(Snapshot Snapshot, SchedulePlan Plan, OrchestratorSettings Settings);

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

    private void RunForeman(ContextCycler cycler, CancellationToken cancel)
    {
        ForemanLoop? loop = null;
        DispatchLease? lease = null;
        string? failure = null, mode = null;
        var tick = OrchestratorSettings.SecondsSpan(OrchestratorSettings.DefaultForemanTickSeconds);
        while (!cancel.WaitHandle.WaitOne(tick))
            try
            {
                // The daemon's first tick hasn't planned yet.
                if (foremanInput is not { } input) continue;
                tick = OrchestratorSettings.SecondsSpan(input.Settings.ForemanTickSeconds, 1);
                var now = ForemanModes.Normalize(input.Settings.ForemanMode) ?? ForemanModes.Off;
                if (now != mode && (mode is not null || now != ForemanModes.Off)) Say(LogEventLevel.Information, $"foreman: {now}");
                if (now == ForemanModes.Off)
                {
                    if (mode != now) ForemanLoop.SaveOff(store, DateTime.UtcNow);
                    loop?.Dispose();
                    lease?.Dispose();
                    (loop, lease, mode) = (null, null, now);
                    continue;
                }
                mode = now;
                lease ??= new DispatchLease(store.Directory, ForemanLoop.LeaseName, store.Db);
                if (!lease.TryAcquire()) continue;
                loop ??= new ForemanLoop(cycler, store, line => Say(LogEventLevel.Information, line));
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
