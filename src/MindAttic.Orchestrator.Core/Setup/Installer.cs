using System.Diagnostics;
using System.Text;

namespace MindAttic.Orchestrator.Setup;

/// <summary>
/// Makes the single exe self-installing: drop it anywhere and double-click it. Run from outside the
/// install folder, it copies itself in and hands over to that copy. Every start of the installed copy
/// then checks (cheaply) that the daemon is running and the shortcuts exist and point at it, and fixes
/// whatever doesn't, so there is no setup step, and a moved or upgraded exe repairs itself. Starting the
/// daemon at logon and keeping it running is MindAttic.Scheduler's job (its Orchestrator.Daemon job, M.WD-T5,
/// runs this exe with <see cref="DaemonArg"/>); this exe no longer registers a scheduled task of its own (M.ORCH-T475).
/// </summary>
public sealed class Installer
{
    /// <summary>File name of the installed dashboard executable.</summary>
    public const string ExeName = Term.AppExes.Wpf + ".exe";
    /// <summary>The exe's name before M.ORCH-T844: an install still holding it is upgraded in place (its copy stopped, then removed).</summary>
    public const string LegacyExeName = "MindAttic.Orchestrator.exe";
    /// <summary>The logon task this exe registered before WatchDog took the daemon over (M.ORCH-T475). Never registered
    /// now; still ended on an upgrade and deleted on an uninstall, for a machine that has it yet.</summary>
    public const string LegacyTaskName = @"\MindAttic\Orchestrator\Orchestrator daemon";
    /// <summary>The headless daemon exe (M.ORCH-T1942), installed beside <see cref="ExeName"/>: what every <see cref="DaemonArg"/>
    /// launch hands off to when it is there (M.ORCH-T1943).</summary>
    public static readonly string DaemonExeName = Term.AppExes.FileName("MindAttic.Orchestrator.Daemon");
    /// <summary>Command-line argument that starts the exe as the background daemon.</summary>
    public const string DaemonArg = "--daemon";
    /// <summary>File name of the shortcut the installer creates.</summary>
    public const string ShortcutName = "MindAttic Orchestrator.lnk";

    /// <summary>Held by the running daemon, so the dashboard can tell whether one is up without WMI.</summary>
    public const string DaemonMutex = @"Local\MindAttic.Orchestrator.Daemon";

    /// <summary>The event a dashboard (process <paramref name="pid"/>) waits on to exit: an upgrade's way to close it, and a newer
    /// dashboard's way to retire one an older build left hidden in the tray (M.ORCH-T183), which has no window to close.</summary>
    public static string DashboardExitEvent(int pid) => $@"Local\MindAttic.Orchestrator.Dashboard.Exit.{pid}";

    /// <summary>The install folder in the setup's Release folder (<c>R:\Apps\MindAttic.Orchestrator</c> on the rig, M.ORCH-T2669), used
    /// when it is writable or already holds the install.</summary>
    public static readonly string PreferredDir = Term.SetupConfig.Current.OrchestratorDir;
    /// <summary>The per-user Programs folder, used when the preferred one is not writable.</summary>
    public static readonly string FallbackDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MindAttic.Orchestrator");

    /// <summary>An installer for the folder <see cref="ChooseInstallDir"/> picks.</summary>
    public Installer() : this(ChooseInstallDir(PreferredDir, FallbackDir)) { }

    /// <summary>An installer for <paramref name="installDir"/> (tests point it at a temp folder).</summary>
    public Installer(string installDir) => InstallDir = installDir;

    /// <summary>The folder the exe is installed into.</summary>
    public string InstallDir { get; }
    /// <summary>Full path of the installed exe.</summary>
    public string InstalledExe => Path.Combine(InstallDir, ExeName);
    /// <summary>Full path of the installed headless daemon exe (M.ORCH-T1943), whether or not it is there yet.</summary>
    public string InstalledDaemonExe => Path.Combine(InstallDir, DaemonExeName);

    /// <summary>The Release folder's (M.ORCH-T2669) when it's writable or already holds the install; otherwise per-user Programs.</summary>
    internal static string ChooseInstallDir(string preferred, string fallback)
    {
        foreach (var name in new[] { ExeName, LegacyExeName })
        {
            if (File.Exists(Path.Combine(preferred, name))) return preferred;
            if (File.Exists(Path.Combine(fallback, name))) return fallback;
        }
        try
        {
            Directory.CreateDirectory(preferred);
            var probe = Path.Combine(preferred, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return fallback; }
    }

    /// <summary>
    /// A dev or test build never installs itself on a double-click: bin\Debug, bin\Release, obj, anything
    /// inside a git checkout or worktree (a repo's artifacts folder, a worktree's publish), a *.worktrees
    /// folder, or the temp folder (an agent's scratch copy). Only <c>--install</c> installs those. Nor does a
    /// framework-dependent build (its <c>.dll</c> beside it, like a Debug build in bin): installing copies the exe alone.
    /// </summary>
    public static bool IsDevBuild(string exePath) => IsDevBuild(exePath, Path.GetTempPath());

    internal static bool IsDevBuild(string exePath, string tempDir)
    {
        if (File.Exists(Path.ChangeExtension(exePath, ".dll"))) return true;
        if (exePath.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ||
            exePath.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase) ||
            exePath.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) ||
            exePath.Contains(@".worktrees\", StringComparison.OrdinalIgnoreCase))
            return true;
        string full;
        try { full = Path.GetFullPath(exePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (!string.IsNullOrWhiteSpace(tempDir))
        {
            var temp = Path.GetFullPath(tempDir).TrimEnd('\\') + '\\';
            if (full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return true;
        }
        // A worktree's .git is a file, a checkout's a folder.
        for (var dir = Path.GetDirectoryName(full); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return true;
        }
        return false;
    }

    /// <summary>
    /// Why <paramref name="runningExe"/> mustn't replace the installed copy, or null when it may: an
    /// installed exe built later than this one is never downgraded (a copy keeps its build's write time), and the build
    /// already installed (the run menu's Release deploy run.ps1 just installed, MAT-T298) opens the installed copy
    /// instead of installing again.
    /// </summary>
    public string? WhyNotReplace(string runningExe) =>
        IsSameBuild(runningExe) ? $"the installed {InstalledExe} is this build" : NewerInstalled(runningExe);

    private string? NewerInstalled(string runningExe)
    {
        if (IsInstalled(runningExe) || !File.Exists(InstalledExe)) return null;
        var installed = File.GetLastWriteTimeUtc(InstalledExe);
        var mine = File.GetLastWriteTimeUtc(runningExe);
        return installed > mine
            ? $"the installed {InstalledExe} ({installed.ToLocalTime():yyyy-MM-dd HH:mm}) is newer than this build ({mine.ToLocalTime():yyyy-MM-dd HH:mm})"
            : null;
    }

    /// <summary>Whether <paramref name="runningExe"/>, run from elsewhere, is byte for byte the installed exe.</summary>
    public bool IsSameBuild(string runningExe)
    {
        if (IsInstalled(runningExe) || !File.Exists(InstalledExe) || !File.Exists(runningExe)) return false;
        if (new FileInfo(runningExe).Length != new FileInfo(InstalledExe).Length) return false;
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var a = File.OpenRead(runningExe);
        using var b = new FileStream(InstalledExe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return sha.ComputeHash(a).AsSpan().SequenceEqual(sha.ComputeHash(b));
    }

    /// <summary>Whether two paths name the same file; an empty one (a shortcut with no icon set reports ",0") names none.</summary>
    public static bool SamePath(string a, string b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="runningExe"/> is the installed copy rather than a build output run in place.</summary>
    public bool IsInstalled(string runningExe) => SamePath(runningExe, InstalledExe);

    /// <summary>True when a daemon process holds <see cref="DaemonMutex"/>.</summary>
    public static bool DaemonRunning() => Mutex.TryOpenExisting(DaemonMutex, out var m) && Dispose(m);

    private static bool Dispose(IDisposable d) { d.Dispose(); return true; }

    /// <summary>
    /// Copies <paramref name="runningExe"/> over the installed copy. An installed daemon or dashboard
    /// holds that file open, so they're stopped first (it's an upgrade; the daemon restarts after).
    /// </summary>
    public void Install(string runningExe, bool force = false)
    {
        if (!force && NewerInstalled(runningExe) is { } why) throw new IOException($"Not installing: {why}. Pass --force to install it anyway.");
        Directory.CreateDirectory(InstallDir);
        StopInstalledCopies();
        // Chosen before the copy: a copy that fails partway can leave a truncated file at InstalledExe, which is no exe to restart.
        var old = File.Exists(InstalledExe) ? InstalledExe : LegacyExe;
        try { CopyOverInstalled(runningExe); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Stopped for nothing (the old exe still locked, say by an elevated dashboard): the old install's daemon runs
            // again, or pacing and the hooks' holds stay off until the next logon (M.ORCH-T353).
            // The copy's failure is what's reported: a daemon that can't start too (no old exe there) mustn't replace it.
            try { if (!DaemonRunning() && File.Exists(old)) StartDaemon(old); }
            catch (InvalidOperationException startEx) { OrchestratorLog.For("Installer").Warning(startEx, "Restarting the old daemon after a failed copy failed; contained"); }
            throw;
        }
        InstallLegacyCopy(runningExe);
        InstallDaemonCopy(runningExe);
        foreach (var aside in SafeFiles(InstallDir, ExeName + ".*.old").Concat(SafeFiles(InstallDir, LegacyExeMigration.OldExeName + ".*.old")))
            try { File.Delete(aside); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (LegacyExeMigration.Run(InstallDir) is { } migrated) OrchestratorLog.For("Installer").Information("Install: {Did:l}", migrated);
        CleanupTermHosts();
        CleanupGateways();
        CleanupTermViewers();
    }

    /// <summary>
    /// Copies <paramref name="runningExe"/> over <see cref="InstalledExe"/> (M.ORCH-T1416). With CLIs busy, a copy of the old build
    /// was found holding it again between <see cref="StopInstalledCopies"/> and the copy, failing the install twice running, so a
    /// locked file is stopped and retried, then moved aside (a running exe can be renamed) for the new build to take its place,
    /// and whatever still runs from the moved file is stopped, so the daemon that starts next is this build's.
    /// </summary>
    private void CopyOverInstalled(string runningExe)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { File.Copy(runningExe, InstalledExe, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 3)
            {
                Thread.Sleep(1000);
                StopInstalledCopies();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(InstalledExe))
            {
                var aside = $"{InstalledExe}.{Environment.ProcessId}.{DateTime.UtcNow:yyyyMMddHHmmss}.old";
                File.Move(InstalledExe, aside, overwrite: true);
                try { File.Copy(runningExe, InstalledExe, overwrite: true); }
                catch (Exception)
                {
                    // No whole new build landed: the old one goes back, over nothing or over a partly written copy (disk full
                    // partway), which is no exe to restart the daemon from.
                    File.Move(aside, InstalledExe, overwrite: true);
                    throw;
                }
                StopInstalledCopies();
                return;
            }
        }
    }

    /// <summary>
    /// Scheduler's logon job, the Launcher and Tickets Desktop's links still start the old-named exe, so it is kept, but as a copy of
    /// this build (M.ORCH-T999): left as the pre-rename build, logon ran the old daemon (no gateway, no fallback viewers, none of the
    /// newer bus kinds), EnsureDaemon kept it, and an old dashboard started by those links rewrote every CLI's hooks to its old
    /// versions. A copy run by that name never runs as itself: it forwards to <see cref="ExeName"/> beside it (<see cref="ForwardTarget"/>),
    /// so it takes no mutex, holds no pipe and writes no hooks. A copy the old exe still locks moves the old file aside first
    /// (a running exe can be renamed), so no old build stays under the name. Never throws.
    /// </summary>
    private void InstallLegacyCopy(string runningExe)
    {
        try { File.Copy(runningExe, LegacyExe, overwrite: true); return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        string? aside = null;
        try
        {
            if (File.Exists(LegacyExe)) File.Move(LegacyExe, aside = $"{LegacyExe}.{Environment.ProcessId}.{DateTime.UtcNow:yyyyMMddHHmmss}.old", overwrite: true);
            File.Copy(runningExe, LegacyExe, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The old exe goes back rather than being swept below with the other .old files (M.ORCH-T2297).
            try { if (aside is not null && File.Exists(aside)) File.Move(aside, LegacyExe, overwrite: true); }
            catch (Exception restoreEx) when (restoreEx is IOException or UnauthorizedAccessException) { OrchestratorLog.For("Installer").Warning(restoreEx, "Putting the old {Exe:l} back failed", LegacyExe); }
            OrchestratorLog.For("Installer").Warning(ex, "Copying this build over {Exe:l} failed; the old one is kept", LegacyExe);
            return;
        }
        foreach (var old in SafeFiles(InstallDir, LegacyExeName + ".*.old"))
            try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The headless daemon exe (M.ORCH-T1944): run.ps1 publishes <see cref="DaemonExeName"/> beside the dashboard exe it installs from,
    /// and it is copied in beside <see cref="InstalledExe"/>, so the daemon that restarts after the upgrade (<see cref="EnsureDaemon"/>,
    /// through <see cref="DaemonStartInfo"/>) is this build's. <see cref="StopInstalledCopies"/> has already stopped the old one; a copy
    /// it still locks is moved aside first (a running exe can be renamed) and whatever still runs from it is stopped. With no daemon
    /// exe beside <paramref name="runningExe"/> (a lone drag-and-drop exe) the installed one is left as it is. Never throws.
    /// </summary>
    private void InstallDaemonCopy(string runningExe)
    {
        var source = Path.Combine(Path.GetDirectoryName(runningExe) ?? "", DaemonExeName);
        if (!File.Exists(source) || SamePath(source, InstalledDaemonExe)) return;
        try { File.Copy(source, InstalledDaemonExe, overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(InstalledDaemonExe))
                    File.Move(InstalledDaemonExe, $"{InstalledDaemonExe}.{Environment.ProcessId}.{DateTime.UtcNow:yyyyMMddHHmmss}.old", overwrite: true);
                File.Copy(source, InstalledDaemonExe, overwrite: true);
                StopInstalledCopies();
            }
            catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException)
            {
                // A partly written copy is no exe to forward to: removed, the dashboard exe runs the daemon itself (DaemonForwardTarget).
                if (File.Exists(InstalledDaemonExe) && new FileInfo(InstalledDaemonExe).Length != new FileInfo(source).Length)
                    try { File.Delete(InstalledDaemonExe); } catch (Exception ex3) when (ex3 is IOException or UnauthorizedAccessException) { }
                OrchestratorLog.For("Installer").Warning(ex2, "Installing the headless daemon exe failed; contained");
            }
        }
        foreach (var old in SafeFiles(InstallDir, DaemonExeName + ".*.old"))
            try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string[] SafeFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// The exe a copy started as <paramref name="self"/> hands its launch to, or null when it runs as itself: a copy named
    /// <see cref="LegacyExeName"/> with <see cref="ExeName"/> beside it forwards there with the same arguments (M.ORCH-T999), so the
    /// daemon, the dashboard and the hooks only ever run under the one name.
    /// </summary>
    public static string? ForwardTarget(string self)
    {
        if (!string.Equals(Path.GetFileName(self), LegacyExeName, StringComparison.OrdinalIgnoreCase)) return null;
        var target = Path.Combine(Path.GetDirectoryName(self) ?? "", ExeName);
        return File.Exists(target) && !SamePath(target, self) ? target : null;
    }

    /// <summary>
    /// The headless daemon exe a <see cref="DaemonArg"/> launch of <paramref name="self"/> (the dashboard exe or its old-named copy)
    /// hands off to (M.ORCH-T1943): <see cref="DaemonExeName"/> beside it, or null when that isn't there (an install from before
    /// M.ORCH-T1942), and the launch then runs the daemon as before. So Scheduler's jobs.json, the Run value and every other
    /// <c>--daemon</c> start keep working unchanged while the daemon itself runs in the exe that has no WPF.
    /// </summary>
    public static string? DaemonForwardTarget(string self)
    {
        var target = Path.Combine(Path.GetDirectoryName(self) ?? "", DaemonExeName);
        return File.Exists(target) && !SamePath(target, self) ? target : null;
    }

    /// <summary>Deletes the TermHost versions older than the newest that no process runs from (M.ORCH-T932). The daemon repeats it
    /// on a slow tick, for the versions that were still in use now. Never throws.</summary>
    public void CleanupTermHosts()
    {
        try { Term.TermHostInstalls.Cleanup(Term.TermHostInstalls.Root(InstallDir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    /// <summary>Deletes the Gateway versions older than the newest that no process runs from (M.ORCH-T967). Never throws.</summary>
    public void CleanupGateways()
    {
        try { Term.GatewayInstalls.Cleanup(Term.GatewayInstalls.Root(InstallDir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    /// <summary>Deletes the TermViewer versions older than the newest that no open viewer runs from (M.ORCH-T960). Never throws.</summary>
    public void CleanupTermViewers()
    {
        try { Term.TermViewerInstalls.Cleanup(Term.TermViewerInstalls.Root(InstallDir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private string LegacyExe => Path.Combine(InstallDir, LegacyExeName);

    /// <summary>The WPF dashboard exe before M.ORCH-T3635, which <see cref="LegacyExeMigration"/> moves the install off.</summary>
    private string LegacyWpfExe => Path.Combine(InstallDir, LegacyExeMigration.OldExeName);

    /// <summary>An old build <see cref="CopyOverInstalled"/> or <see cref="InstallDaemonCopy"/> moved aside: <c>{InstalledExe}.{pid}.{stamp}.old</c>
    /// (or the same for <see cref="InstalledDaemonExe"/>) in the install folder.</summary>
    private bool IsMovedAside(string path) =>
        SamePath(Path.GetDirectoryName(path) ?? "", InstallDir) &&
        (Path.GetFileName(path).StartsWith(ExeName + ".", StringComparison.OrdinalIgnoreCase) ||
         Path.GetFileName(path).StartsWith(DaemonExeName + ".", StringComparison.OrdinalIgnoreCase) ||
         Path.GetFileName(path).StartsWith(LegacyExeMigration.OldExeName + ".", StringComparison.OrdinalIgnoreCase)) &&
        path.EndsWith(".old", StringComparison.OrdinalIgnoreCase);

    /// <summary>Stops the installed dashboard and daemon, by their exact exe paths: the dashboard exe, its old-named copy, the dashboard
    /// under its name before M.ORCH-T3635 (so its files can go, M.ORCH-T3636) and the headless daemon exe (M.ORCH-T1944). Never a TermHost (M.ORCH-T932): it is a different exe name under <c>TermHost\&lt;version&gt;\</c>, each
    /// running CLI keeps its host across an upgrade, and the path check below leaves anything under that folder alone.</summary>
    public void StopInstalledCopies()
    {
        EndLegacyTask();
        var installed = new[] { InstalledExe, LegacyExe, LegacyWpfExe, InstalledDaemonExe };
        foreach (var p in new[] { ExeName, LegacyExeName, LegacyExeMigration.OldExeName, DaemonExeName }.SelectMany(n => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(n))))
        {
            try
            {
                if (p.Id == Environment.ProcessId || p.MainModule?.FileName is not { } path || !(installed.Any(e => SamePath(path, e)) || IsMovedAside(path))) continue;
                // Asked to exit first, so it flushes its log (and an older build disposes its tray icon); killed only if it doesn't.
                if (EventWaitHandle.TryOpenExisting(DashboardExitEvent(p.Id), out var exit))
                    using (exit) { exit.Set(); p.WaitForExit(5000); }
                if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero) { p.CloseMainWindow(); p.WaitForExit(5000); }
                if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
            finally { p.Dispose(); }
        }
    }

    /// <summary>Starts the daemon from <paramref name="exe"/> when none is running, as Scheduler would at logon: after an upgrade
    /// stopped it, pacing and the hooks' holds don't stay off until the next logon. Registers nothing (M.ORCH-T475).
    /// Returns what it did, or null when one was already up.</summary>
    public string? EnsureDaemon(string exe)
    {
        // The host runs it (M.ORCH-T1473).
        if (DaemonRunning() || !MachineTopology.Current.RunsDaemon) return null;
        StartDaemon(exe);
        return "started the daemon";
    }

    /// <summary>How the daemon is started: <paramref name="exe"/> <see cref="DaemonArg"/>, from its own folder, windowless. The headless
    /// exe beside it is started straight away when it is there (M.ORCH-T1943), rather than a dashboard exe that would only forward.</summary>
    public static ProcessStartInfo DaemonStartInfo(string exe)
    {
        exe = DaemonForwardTarget(exe) ?? exe;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        psi.ArgumentList.Add(DaemonArg);
        return psi;
    }

    /// <summary>MindAttic.Scheduler's job that starts the daemon at logon (M.ORCH-T475).</summary>
    public const string SchedulerDaemonTask = @"\MindAttic\Scheduler\Orchestrator.Daemon";

    /// <summary>The per-user Run value that starts the daemon at logon on a PC without MindAttic.Scheduler (M.ORCH-T1558).</summary>
    public const string LogonValueName = "MindAttic.Orchestrator.Daemon";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>
    /// The daemon at logon on a release install (M.ORCH-T1558): Scheduler's job does it where Scheduler is installed, and this
    /// stands aside (its Run value removed); a PC with no such job, a new user's, gets a per-user Run value instead, so pacing
    /// and the hooks' holds are on after a restart before anyone opens the dashboard. The daemon is single-instance, so the two
    /// meeting is harmless. Returns what it changed, or null.
    /// </summary>
    public static string? EnsureLogonStart(string exe)
    {
        if (!MachineTopology.Current.RunsDaemon) return null;
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        var current = key.GetValue(LogonValueName) as string;
        if (Run("schtasks", "/Query", "/TN", SchedulerDaemonTask).Code == 0)
        {
            if (current is null) return null;
            key.DeleteValue(LogonValueName, throwOnMissingValue: false);
            return "left the daemon's logon start to Scheduler";
        }
        var wanted = $"\"{exe}\" {DaemonArg}";
        if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return null;
        key.SetValue(LogonValueName, wanted);
        return "starts the daemon at logon (no Scheduler job)";
    }

    /// <summary>Test seam: ends the legacy logon task (machine-wide). Tests replace it so an install into a temp folder never stops the
    /// real task; restore <see cref="DefaultEndLegacyTask"/> afterwards.</summary>
    internal static Action EndLegacyTask = DefaultEndLegacyTask;
    internal static void DefaultEndLegacyTask() => Run("schtasks", "/End", "/TN", LegacyTaskName);

    /// <summary>Test seam: starts the daemon from an exe (a real process). Tests replace it so no install starts a real daemon;
    /// restore <see cref="DefaultStartDaemon"/> afterwards.</summary>
    internal static Action<string> StartDaemonHook = DefaultStartDaemon;

    private static void StartDaemon(string exe) => StartDaemonHook(exe);

    internal static void DefaultStartDaemon(string exe)
    {
        // Outside the caller's job (M.ORCH-T1691): an install run from a hosted CLI leaves a daemon that outlives that CLI.
        try { Term.Breakaway.Start(DaemonStartInfo(exe)); }
        catch (System.ComponentModel.Win32Exception ex) { throw new InvalidOperationException($"Couldn't start the daemon: {ex.Message}", ex); }
    }

    /// <summary>The shortcut files this installer owns, one per place it puts <see cref="ShortcutName"/>.</summary>
    public static IReadOnlyList<string> ShortcutPaths() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MindAttic", ShortcutName),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName),
    ];

    /// <summary>What a source checkout's run.ps1 writes beside the installed exe: the shared run menu (deploy-lib.ps1's
    /// Write-RunBat, MAT-T298), 1) Redeploy, 2) Run Debug, 3) Run Release, where 13 is Deploy &amp; Run.</summary>
    public const string LauncherName = "run.bat";

    /// <summary>What the shortcuts open: the <see cref="LauncherName"/> beside <paramref name="exe"/> when there is one, so every
    /// open runs the newest build; otherwise (a drag-and-drop install, no checkout) the exe itself.</summary>
    public static string ShortcutTarget(string exe)
    {
        var launcher = Path.Combine(Path.GetDirectoryName(exe)!, LauncherName);
        return File.Exists(launcher) ? launcher : exe;
    }

    /// <summary>Start menu and desktop shortcuts to <see cref="ShortcutTarget"/>, showing <paramref name="exe"/>'s embedded icon;
    /// only (re)written when missing, pointing elsewhere or taking their icon from elsewhere.</summary>
    public static string? EnsureShortcuts(string exe)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return null;
        dynamic shell = Activator.CreateInstance(shellType)!;
        var icon = exe + ",0";
        var target = ShortcutTarget(exe);
        var made = 0;
        foreach (var path in ShortcutPaths())
        {
            dynamic link = shell.CreateShortcut(path);
            if (File.Exists(path) && SamePath((string)link.TargetPath, target)
                && SamePath(((string)link.IconLocation).Split(',')[0], exe) && (int)link.WindowStyle == 1) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            link.TargetPath = target;
            link.IconLocation = icon;
            // 1 = normal: the launcher opens with a menu to answer (1) Deploy & Run, 2) Run, MAT-T67), so it can't start minimized.
            link.WindowStyle = 1;
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.Description = "Every agent session across the workspace: status, budget and pace, the ticket queue";
            link.Save();
            made++;
        }
        return made == 0 ? null : $"made {made} shortcut{(made == 1 ? "" : "s")}";
    }

    /// <summary>Removes the legacy logon task (if it's still there), the shortcuts, the installed exe's companions and the gate hooks it registered in every CLI's
    /// settings (M.ORCH-T439); the running exe can't delete itself. Returns what was done to the hooks, or null when none were there.</summary>
    public string? Uninstall()
    {
        StopInstalledCopies();
        Run("schtasks", "/Delete", "/TN", LegacyTaskName, "/F");
        foreach (var path in ShortcutPaths())
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(LogonValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
        // After the daemon is stopped, so it can't register them again.
        return AgentGateRemoval.Remove();
    }

    // Bounded: a hung schtasks would otherwise hang uninstall with the daemon already stopped.
    private static (int Code, string Output) Run(string file, params string[] args) => MachineSetup.Run(file, args, TimeSpan.FromMinutes(1));
}
