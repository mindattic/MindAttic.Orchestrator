using MindAttic.SideBar.Sessions;

namespace MindAttic.SideBar.Setup;

/// <summary>
/// Notices that no daemon runs and asks its owner for one (M.ORCH-T4999, docs/SERVICES.md section 1b), in UiHost and in the gateway
/// the daemon started. Asks at once when it begins with none running; after that a daemon must be gone at two checks in a row
/// (<see cref="Settings.OrchestratorSettings.DaemonWatchSeconds"/>), so a deploy that stops and restarts it is left to do so. While
/// asking brings none up, it asks less often, up to <see cref="Settings.OrchestratorSettings.DaemonRestartMaxSeconds"/>.
/// </summary>
public sealed class DaemonWatch(Action<string> say)
{
    /// <summary>Whether a daemon runs; a test's stands in.</summary>
    internal Func<bool> Running { get; init; } = () => Installer.DaemonRunning() || Installer.OrchestratorDaemonRunning();

    /// <summary>Asks for one and says what that did, null for nothing; a test's records instead.</summary>
    internal Func<string?> Ask { get; init; } = DefaultAsk;

    private bool wasMissing = true; // so the first check asks at once
    private int asked;
    private string? lastSaid;

    /// <summary>One check; returns how long to wait before the next.</summary>
    internal TimeSpan Check()
    {
        var every = SessionTimings.DaemonWatchEvery;
        try
        {
            if (Running())
            {
                (wasMissing, asked, lastSaid) = (false, 0, null);
                return every;
            }
            if (!wasMissing)
            {
                wasMissing = true;
                return every;
            }
            Say(Ask());
        }
        catch (Exception ex) { Say($"couldn't get the daemon started: {ex.Message}"); }
        var longest = Math.Max(every.Ticks, SessionTimings.DaemonRestartMax.Ticks);
        return TimeSpan.FromTicks(Math.Min(longest, every.Ticks << Math.Min(asked++, 10)));
    }

    /// <summary>Checks until <paramref name="stop"/>. Never throws.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var wait = Check();
            try { await Task.Delay(wait, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    // The same answer again (no install, say) is said once until a daemon runs.
    private void Say(string? line)
    {
        if (line is null || line == lastSaid) return;
        lastSaid = line;
        say(line);
    }

    private static string? DefaultAsk()
    {
        var installer = new Installer();
        return File.Exists(installer.InstalledDaemonExe)
            ? installer.EnsureDaemon(installer.InstalledDaemonExe)
            : $"has no daemon exe at {installer.InstalledDaemonExe}; the daemon is not started";
    }
}
