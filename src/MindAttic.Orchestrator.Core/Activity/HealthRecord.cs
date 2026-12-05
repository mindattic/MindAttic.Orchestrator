using System.Diagnostics;

namespace MindAttic.Orchestrator.Activity;

/// <summary>
/// What the daemon keeps of the machine's health for <c>orchestrator health --week</c> (M.ORCH-T2826): every
/// <c>HealthSampleSeconds</c> one compact MindAttic.Log row (commit %, free RAM, the daemon's and the dashboard's working set,
/// all whole numbers so the stored properties read back the same in any culture), and a clean-stop marker the headless daemon
/// logs when it is asked to exit, so a start with no clean stop before it is an unexpected exit. Both are pruned with the rest
/// of the log at <c>LogKeepDays</c>.
/// </summary>
public static class HealthRecord
{
    /// <summary>The sample row's message template (read back by HealthWeekCommand from its PropertiesJson).</summary>
    public const string SampleTemplate = "Health sample: commit {CommitPercent}%, {FreeRamMb} MB RAM free, daemon {DaemonMb} MB, dashboard {DashboardMb} MB";

    /// <summary>The headless daemon's start, as MindAttic.Orchestrator.Daemon logs it.</summary>
    public const string StartTemplate = "Headless daemon started (pid {Pid}, {Exe:l})";

    /// <summary>The headless daemon's planned exit: it was asked to stop (an upgrade or install making way).</summary>
    public const string CleanStopTemplate = "Headless daemon stopped cleanly (pid {Pid})";

    private const double Mb = 1024.0 * 1024;

    /// <summary>Starts keeping a sample every <c>HealthSampleSeconds</c> (read again each time) on a background thread, for this
    /// process's life. Called once by <see cref="Setup.DaemonHost.Start"/>.</summary>
    public static void StartKeeping() =>
        new Thread(() =>
        {
            for (;;)
            {
                Keep();
                var s = new Settings.JsonStore().TryLoadSettings(out var loaded) ? loaded : new Settings.OrchestratorSettings();
                Thread.Sleep(Settings.OrchestratorSettings.SecondsSpan(Math.Clamp(s.HealthSampleSeconds, 5, 86_400)));
            }
        }) { IsBackground = true, Name = "HealthRecord", Priority = ThreadPriority.BelowNormal }.Start();

    /// <summary>Logs one sample row: the machine's commit and free RAM, this process's working set and the largest running
    /// dashboard's (0 when none runs). Never throws.</summary>
    public static void Keep()
    {
        try
        {
            if (MachineHealth.Memory() is not { } m) return;
            OrchestratorLog.For("Daemon").Information(SampleTemplate,
                (int)Math.Round(m.CommitPercent), (long)Math.Round(m.FreeGb * 1024), (long)Math.Round(Environment.WorkingSet / Mb), DashboardWorkingSetMb());
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
    }

    /// <summary>The largest working set (MB) of a running dashboard exe, under its name or its old one; 0 when none runs.</summary>
    internal static long DashboardWorkingSetMb()
    {
        long most = 0;
        foreach (var name in new[] { Setup.Installer.ExeName, Setup.Installer.LegacyExeName })
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name)))
                using (p)
                {
                    if (p.Id == Environment.ProcessId) continue; // the dashboard exe's legacy --daemon mode is this daemon
                    try { most = Math.Max(most, (long)Math.Round(p.WorkingSet64 / Mb)); }
                    catch (InvalidOperationException) { } // exited while we looked
                }
        return most;
    }
}
