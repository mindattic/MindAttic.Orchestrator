using System.Diagnostics;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.UiHost.Chats;

/// <summary>
/// Starts ChatHost when UiHost starts and none is running (M.ORCH-T4720), so the chats slice and <see cref="ChatAllocator"/> work
/// without a chat page open; <see cref="ChatHostLink"/> then connects as it does to any ChatHost, and calls <see cref="EnsureRunning"/>
/// again whenever it can't reach one, so a ChatHost that exits later is started again (M.ORCH-T4722). Found from
/// <see cref="ChatHostLaunches"/> with UiHost's own folder, started with <see cref="Breakaway"/> so it outlives UiHost and the job UiHost
/// runs in, and never stopped: ChatHost's lock makes a second start exit. Skipped in session 0, where there is no desktop for its chats.
/// A restart waits <see cref="MinBackoff"/> after the last start, doubling up to <see cref="MaxBackoff"/> while each ChatHost exits within
/// <see cref="MaxBackoff"/> of being started.
/// </summary>
public sealed class ChatHostStarter(ILogger<ChatHostStarter> log) : IHostedService
{
    private static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private readonly Lock gate = new();
    private long lastStart;
    private TimeSpan backoff = MinBackoff;
    private bool warnedNotFound;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        EnsureRunning();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Starts ChatHost when chathost.json names no live process and the backoff since the last start has passed.</summary>
    public void EnsureRunning()
    {
        if (Process.GetCurrentProcess().SessionId == 0) return;
        if (FlowProcesses.DiscoveryPid(ChatHostLaunches.DiscoveryFileName) is { } pid && Breakaway.TryOpen(pid) is { } running)
        {
            using (running)
                if (!running.HasExited) return;
        }

        lock (gate)
        {
            if (lastStart != 0)
            {
                var since = Stopwatch.GetElapsedTime(lastStart);
                if (since < backoff) return;
                backoff = since < MaxBackoff ? TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks)) : MinBackoff;
            }

            var (launch, searched) = ChatHostLaunches.ForThisProcess();
            if (launch is null)
            {
                if (!warnedNotFound) log.LogWarning("ChatHost was not found to start. Searched: {Searched}", string.Join("; ", searched.Select(l => l.File)));
                warnedNotFound = true;
                return;
            }
            lastStart = Stopwatch.GetTimestamp();
            try
            {
                var started = Breakaway.Start(new ProcessStartInfo(launch.Command, launch.Arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(launch.File)!,
                });
                log.LogInformation("Started ChatHost {File} (pid {Pid}{Inside}).", launch.File, started.Pid, started.BrokeAway ? "" : ", inside UiHost's job");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException or InvalidOperationException)
            {
                log.LogWarning("ChatHost {File} could not be started: {Error}", launch.File, ex.Message);
            }
        }
    }
}
