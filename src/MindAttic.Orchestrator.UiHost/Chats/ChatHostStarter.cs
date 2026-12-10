using System.Diagnostics;
using MindAttic.Orchestrator.Chats;
using MindAttic.Orchestrator.Term;
using MindAttic.Orchestrator.Ui.Dashboard.Flow;

namespace MindAttic.Orchestrator.UiHost.Chats;

/// <summary>
/// Starts ChatHost when UiHost starts and none is running (M.ORCH-T4720), so the chats slice and <see cref="ChatAllocator"/> work
/// without a chat page open; <see cref="ChatHostLink"/> then connects as it does to any ChatHost. Found from <see cref="ChatHostLaunches"/>
/// with UiHost's own folder, started with <see cref="Breakaway"/> so it outlives UiHost and the job UiHost runs in, and never stopped:
/// ChatHost's lock makes a second start exit. Skipped in session 0, where there is no desktop for its chats.
/// </summary>
public sealed class ChatHostStarter(ILogger<ChatHostStarter> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Process.GetCurrentProcess().SessionId == 0) return Task.CompletedTask;
        if (FlowProcesses.DiscoveryPid(ChatHostLaunches.DiscoveryFileName) is { } pid && Breakaway.TryOpen(pid) is { } running)
        {
            using (running)
                if (!running.HasExited) return Task.CompletedTask;
        }

        var (launch, searched) = ChatHostLaunches.ForThisProcess();
        if (launch is null)
        {
            log.LogWarning("ChatHost was not found to start. Searched: {Searched}", string.Join("; ", searched.Select(l => l.File)));
            return Task.CompletedTask;
        }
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
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
