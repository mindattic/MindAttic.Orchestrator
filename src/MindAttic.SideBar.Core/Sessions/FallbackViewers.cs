using System.Diagnostics;
using MindAttic.SideBar.Platform.Ipc;
using MindAttic.SideBar.Setup;
using MindAttic.SideBar.Term;
using Serilog.Events;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Whether Orchestrator.Wpf (the dashboard) is running (M.ORCH-T960): it holds its single-instance mutex and its show event
/// for its whole life (<see cref="SingleInstance"/>), and a crashed or closed one holds neither. Both are asked for, because a
/// later launch briefly opens the mutex too while it hands over; only the owner creates the show event. Never throws.
/// </summary>
public static class DashboardPresence
{
    /// <summary>Whether the dashboard is running: it holds both its single-instance mutex and its show event.</summary>
    public static bool IsUp() => IsUp(SingleInstance.DashboardName);

    /// <summary>Whether the dashboard's mutex or its show event exists (M.ORCH-T1050): looser than <see cref="IsUp"/>, which
    /// wants both, so a fallback viewer whose link was just taken folds while the dashboard is still starting or handing over,
    /// rather than reconnecting and taking a protocol 1 session back from its tab. Never throws.</summary>
    public static bool IsPresent() => IsPresent(SingleInstance.DashboardName);

    internal static bool IsPresent(string name)
    {
        try
        {
            if (Mutex.TryOpenExisting(SingleInstance.MutexName(name), out var mutex))
            {
                mutex.Dispose();
                return true;
            }
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException or ArgumentException) { }
        try
        {
            return LocalSignal.Current.Exists(SingleInstance.ShowEvent(name));
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException or ArgumentException) { return false; }
    }

    /// <summary>Whether a dashboard runs in an interactive desktop session (M.ORCH-T2817): one started over SSH runs in session 0,
    /// where nobody sees it, so it doesn't count. Asks every dashboard process, whoever started it. Never throws.</summary>
    public static bool InInteractiveSession()
    {
        var sessions = new List<int>();
        foreach (var p in AppExes.DashboardNames.SelectMany(Process.GetProcessesByName))
            using (p)
                try { sessions.Add(p.SessionId); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return InInteractiveSession(sessions);
    }

    /// <summary>Whether any of these dashboard processes' session ids is an interactive one (not session 0, the services').</summary>
    internal static bool InInteractiveSession(IEnumerable<int> sessionIds) => sessionIds.Any(id => id > 0);

    internal static bool IsUp(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(SingleInstance.MutexName(name), out var mutex)) return false;
            mutex.Dispose();
            return LocalSignal.Current.Exists(SingleInstance.ShowEvent(name));
        }
        // It exists but can't be opened (another user's or elevated copy): something holds it, so it's up.
        catch (UnauthorizedAccessException) { return true; }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException or ArgumentException) { return false; }
    }
}

/// <summary>
/// "The dashboard is down" (M.ORCH-T960): not seen up for <see cref="Threshold"/> in a row, so a dashboard restarting for an
/// upgrade, or one still starting, doesn't flash every CLI into its own window. Fed one observation at a time; pure.
/// </summary>
public sealed class DashboardDownWatch(TimeSpan? threshold = null)
{
    /// <summary>How long the dashboard must stay down before it counts as down.</summary>
    public static readonly TimeSpan DefaultThreshold = TimeSpan.FromSeconds(5);

    private DateTime? downSinceUtc;

    /// <summary>How long the dashboard must stay down before it counts as down; <see cref="DefaultThreshold"/> unless one is
    /// passed.</summary>
    public TimeSpan Threshold { get; } = threshold ?? DefaultThreshold;

    /// <summary>When it was first seen down in the current run of downs; null while up.</summary>
    public DateTime? DownSinceUtc => downSinceUtc;

    /// <summary>Down for at least <see cref="Threshold"/> at the last observation.</summary>
    public bool IsDown { get; private set; }

    /// <summary>Records one look at the dashboard; true when it has now been down for at least <see cref="Threshold"/>.</summary>
    public bool Observe(bool up, DateTime nowUtc)
    {
        if (up)
        {
            downSinceUtc = null;
            return IsDown = false;
        }
        downSinceUtc ??= nowUtc;
        // A clock stepped back restarts the count rather than leaving it negative for good.
        if (nowUtc < downSinceUtc) downSinceUtc = nowUtc;
        return IsDown = nowUtc - downSinceUtc.Value >= Threshold;
    }
}

/// <summary>
/// A standalone TermViewer's claim on one session (M.ORCH-T960): an interactive viewer holds this named mutex while its window is
/// open, so the daemon knows the session already has a window and a second viewer of the same session exits at once. A --watch
/// pop-out never holds it (M.ORCH-T977): a read-only window doesn't stand in for the interactive fallback one.
/// </summary>
public static class TermViewerSlot
{
    /// <summary>The mutex a viewer holds while it shows <paramref name="sessionId"/>: its slot.</summary>
    public static string MutexName(string sessionId) => @"Local\MindAttic.Orchestrator.TermViewer." + TermProtocol.Sanitize(sessionId);

    /// <summary>Whether a viewer holds <paramref name="sessionId"/>'s slot. One that can't be read counts as held: no window
    /// is better than a pile of them.</summary>
    public static bool IsHeld(string sessionId)
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName(sessionId), out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException or ArgumentException) { return true; }
    }
}

/// <summary>
/// A CLI's own window is being closed on purpose (M.ORCH-T5459): Show CLI off, <c>clis hide</c> and <c>clis stop</c> mark the
/// session just before they close or end its attach, so the tab's <c>attach --supervised</c> lets the attach go instead of
/// reattaching it. The mark is a file beside the session's record, cleared when the window is shown again.
/// </summary>
public static class AttachClosing
{
    /// <summary>The mark's file for <paramref name="sessionId"/>.</summary>
    public static string PathOf(string sessionId, string? directory = null) =>
        Path.Combine(directory ?? TermSessions.DefaultDirectory, TermProtocol.Sanitize(sessionId) + ".closing");

    /// <summary>Marks <paramref name="sessionId"/>'s window as closing on purpose. Never throws.</summary>
    public static void Mark(string sessionId, string? directory = null)
    {
        try
        {
            var path = PathOf(sessionId, directory);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OrchestratorLog.For("FallbackViewers").Warning("{Id:l}'s window couldn't be marked as closing on purpose ({Why:l})", sessionId, ex.Message);
        }
    }

    /// <summary>Whether <paramref name="sessionId"/>'s window is marked as closing on purpose.</summary>
    public static bool IsMarked(string sessionId, string? directory = null)
    {
        try { return File.Exists(PathOf(sessionId, directory)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Clears <paramref name="sessionId"/>'s mark. Never throws.</summary>
    public static void Clear(string sessionId, string? directory = null)
    {
        try { File.Delete(PathOf(sessionId, directory)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>How long a supervisor gets to exit once its attach child was ended.</summary>
    private static readonly TimeSpan SupervisorExitWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Ends <paramref name="sessionId"/>'s own <paramref name="window"/> process on purpose, for <paramref name="site"/> (the log's
    /// name for the caller). It marks the session, then asks the window to close as its close button would. A Windows Terminal
    /// tab's <c>attach --supervised</c> has no window to ask, so only its attach child is ended: the supervisor sees the mark and
    /// exits 0, which is what makes Windows Terminal close the tab. Killing the supervisor itself exits -1, and the tab stays,
    /// saying "[process exited with code 4294967295 (0xffffffff)]" (M.ORCH-T5536), so a supervisor is never killed; any other window
    /// that didn't close is.
    /// Throws what <see cref="Process"/> throws for a process that is gone or can't be ended.
    /// </summary>
    public static void End(string sessionId, Process window, string site)
    {
        Mark(sessionId);
        if (window.CloseMainWindow() && window.WaitForExit(2000)) return;
        // A supervisor whose attach is already gone is writing its last log entries: a second close must not kill it (M.ORCH-T5563).
        var supervised = Platform.Processes.ProcessPlatform.Current.CommandLine(window.Id)?.Contains("--supervised", StringComparison.OrdinalIgnoreCase) == true;
        var until = DateTime.UtcNow + SupervisorExitWait;
        do
        {
            foreach (var pid in AttachChildren(window))
            {
                supervised = true;
                try
                {
                    using var child = Process.GetProcessById(pid);
                    ProcessReaper.LogEnding(site, child);
                    child.Kill();
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // gone already
            }
            if (!supervised) break;
            if (window.WaitForExit(200)) return;
        }
        while (DateTime.UtcNow < until);
        if (supervised)
        {
            OrchestratorLog.For("FallbackViewers").Information("{Id:l}'s attach is ended for {Site:l}; its supervisor (pid {Pid}) is still exiting", sessionId, site, window.Id);
            return;
        }
        ProcessReaper.LogEnding(site, window);
        window.Kill(entireProcessTree: true);
    }

    /// <summary>The attach processes <paramref name="window"/> started: its direct children running the same program. Both names come
    /// from the snapshot: once a deploy has renamed the running exe, <see cref="Process.ProcessName"/> says
    /// <c>orchestrator.exe.old-N</c> while the snapshot still says <c>orchestrator.exe</c>.</summary>
    private static List<int> AttachChildren(Process window)
    {
        var processes = ProcessTree.Snapshot();
        if (!processes.TryGetValue(window.Id, out var self)) return [];
        return processes.Where(p => p.Value.Parent == window.Id && p.Value.Exe.Equals(self.Exe, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key).ToList();
    }
}

/// <summary>
/// The fallback viewers (M.ORCH-T960): while the dashboard is down (<see cref="DashboardDownWatch"/>), every live hosted CLI
/// (<see cref="TermSessions.Enumerate()"/>) without a viewer gets its own standalone TermViewer window, and one started while it
/// stays down (the Launcher, M.LNCH-T82) gets one within a second or so, from the registry. The windows fold back themselves
/// when the dashboard returns (docs/app-bus.md, "Fallback viewers"). Runs in the always-on daemon on its own thread: every
/// failure is contained and logged, and nothing here can end the daemon.
/// <para>A viewer the person closed (it exits 0) isn't reopened until the dashboard has been back and gone down again; one that
/// crashed (any other exit code) is reopened after a wait that doubles with each crash in a row, and after
/// <see cref="MaxCrashes"/> of them is left closed this time round too (M.ORCH-T974).</para>
/// </summary>
public sealed class FallbackViewers
{
    /// <summary>The TermViewer executable's file name.</summary>
    public const string ExeName = TermViewerInstalls.ExeName;
    /// <summary>The folder under the install dir its versions are deployed to (<c>&lt;Release folder&gt;\MindAttic.Orchestrator\TermViewer\&lt;version&gt;\</c>).</summary>
    public const string FolderName = TermViewerInstalls.FolderName;
    /// <summary>A dev override: the full path of the TermViewer exe to start.</summary>
    public const string ExeVariable = "MINDATTIC_TERMVIEWER";

    /// <summary>How often the fallback viewers' loop checks the dashboard and the sessions while the dashboard is down.</summary>
    public static TimeSpan Every => SessionTimings.FallbackViewersEvery;

    /// <summary>While the dashboard is up the loop waits on its process's exit instead (M.ORCH-T2217), looking again at least
    /// this often in case that wait misses it (another session's copy, a renamed exe).</summary>
    public static TimeSpan UpBackstop => SessionTimings.FallbackViewersUpBackstop;

    /// <summary>How long a started viewer has to claim its slot before the session counts as unviewed again.</summary>
    public static TimeSpan LaunchGrace => SessionTimings.FallbackViewersLaunchGrace;

    private readonly Serilog.ILogger log = OrchestratorLog.For("FallbackViewers");
    private readonly DashboardDownWatch watch;
    private readonly Dictionary<string, Launched> launched = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> dismissed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Crashes> crashes = new(StringComparer.OrdinalIgnoreCase);
    private bool wasDown;
    private string? exe;
    private DateTime exeResolvedUtc = DateTime.MinValue;
    private bool saidMissing;

    /// <summary>Creates the fallback viewers, counting the dashboard down after <paramref name="threshold"/>
    /// (default <see cref="DashboardDownWatch.DefaultThreshold"/>).</summary>
    public FallbackViewers(TimeSpan? threshold = null)
    {
        watch = new DashboardDownWatch(threshold);
        Launch = (exe, session) => StartViewer(exe, session, OwnWindows());
    }

    /// <summary>One started viewer: when, and its process (null when the launcher gave none).</summary>
    private sealed record Launched(DateTime AtUtc, Process? Process);

    /// <summary>A session's viewer crashes in a row (M.ORCH-T974), and when the next window may open.</summary>
    private sealed record Crashes(int Count, DateTime RetryAfterUtc);

    /// <summary>After this many crashes in a row a session's window isn't reopened until the dashboard has been back and gone
    /// down again (M.ORCH-T974).</summary>
    public static int MaxCrashes => SessionTimings.FallbackViewersMaxCrashes;

    /// <summary>The longest wait before reopening a crashed viewer.</summary>
    public static TimeSpan MaxCrashDelay => SessionTimings.FallbackViewersMaxCrashDelay;

    /// <summary>A viewer that ran this long before it crashed starts the count over.</summary>
    public static TimeSpan StableRun => SessionTimings.FallbackViewersStableRun;

    /// <summary>How long to wait before reopening a viewer after its <paramref name="crashes"/>th crash in a row: 2 s, 4 s, 8 s
    /// and so on, capped at <see cref="MaxCrashDelay"/>.</summary>
    public static TimeSpan CrashDelay(int crashes) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Clamp(crashes, 1, 16)), MaxCrashDelay.TotalSeconds));

    /// <summary>Whether the dashboard is up (seam; <see cref="DashboardPresence.IsUp()"/>).</summary>
    public Func<bool> DashboardUp { get; init; } = DashboardPresence.IsUp;
    /// <summary>The hosted sessions on this machine (seam; <see cref="TermSessions.Enumerate()"/>).</summary>
    public Func<IReadOnlyList<TermSessionRecord>> Sessions { get; init; } = TermSessions.Enumerate;
    /// <summary>Whether a viewer holds a session's slot (seam; <see cref="TermViewerSlot.IsHeld"/>).</summary>
    public Func<string, bool> HasViewer { get; init; } = TermViewerSlot.IsHeld;
    /// <summary>The TermViewer exe to start, or null when none is installed (seam).</summary>
    public Func<string?> ResolveExe { get; init; } = DefaultExe;
    /// <summary>Starts a viewer from the exe for a session; its process, or null (seam). By default
    /// <see cref="StartViewer(string, TermSessionRecord, bool)"/>, in own mode while <see cref="OwnWindows"/> says so.</summary>
    public Func<string, TermSessionRecord, Process?> Launch { get; init; }
    /// <summary>Whether each CLI shows in its own window (the CliWindows setting, M.ORCH-T3329): the viewers it starts are then
    /// TermViewer <c>--own</c> windows, which stay when the dashboard comes back. Asked at each launch; false by default.</summary>
    public Func<bool> OwnWindows { get; init; } = () => false;
    /// <summary>Where what it does and what fails is logged; null logs nothing.</summary>
    public Action<LogEventLevel, string>? Say { get; init; }

    /// <summary>Run once each time the dashboard is first counted down, before the sessions are looked at: the chat life rafts
    /// (<see cref="Chats.ChatRafts"/>, M.ORCH-T4894) turn open chats into hosted CLIs here, so this pass already gives them windows.</summary>
    public Action? WentDown { get; init; }
    /// <summary>The memory level now (M.ORCH-T1496); tests stand in their own, since the shared guard is process-wide.</summary>
    public Func<Activity.MemoryState?> Memory { get; init; } = () => Activity.MemoryGuard.Shared.Last;

    /// <summary>
    /// The sessions that need a window now: running (an exited CLI's host only lingers), with a pipe, no viewer holding its slot,
    /// none started for it within <paramref name="grace"/>, and not closed by the person this time round. A slot that can't be
    /// read counts as held.
    /// </summary>
    public static IReadOnlyList<TermSessionRecord> NeedingWindow(IEnumerable<TermSessionRecord> sessions, Func<string, bool> hasViewer,
        IReadOnlyDictionary<string, DateTime> launchedUtc, IReadOnlySet<string> dismissed, DateTime nowUtc, TimeSpan grace)
    {
        var need = new List<TermSessionRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sessions)
        {
            if (s is null || string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Pipe) || s.Exited) continue;
            if (!seen.Add(s.Id) || dismissed.Contains(s.Id)) continue;
            if (launchedUtc.TryGetValue(s.Id, out var at) && nowUtc - at < grace && nowUtc >= at) continue;
            bool held;
            try { held = hasViewer(s.Id); }
            catch (Exception) { held = true; }
            if (!held) need.Add(s);
        }
        return need;
    }

    /// <summary>Runs until <paramref name="cancel"/>: one look every <see cref="Every"/> while the dashboard is down or going,
    /// and while it's up one when its process exits or every <see cref="UpBackstop"/>. Never throws.</summary>
    public void Run(CancellationToken cancel)
    {
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                try { Tick(DateTime.UtcNow); }
                catch (Exception ex) { log.Error(ex, "A fallback viewers pass failed; contained"); }
                try
                {
                    var up = watch.DownSinceUtc is null && launched.Count == 0;
                    if (up ? WaitForDashboardExit(cancel) : cancel.WaitHandle.WaitOne(Every)) return;
                }
                catch (ObjectDisposedException) { return; }
            }
        }
        finally { ForgetDashboards(); }
    }

    private readonly List<Process> dashboards = [];

    /// <summary>Waits until a dashboard process in this session exits, <paramref name="cancel"/>, or <see cref="UpBackstop"/>;
    /// whether it was cancelled. The processes are looked up again only once one has gone.</summary>
    private bool WaitForDashboardExit(CancellationToken cancel)
    {
        // A process handle is a wait handle only on Windows (M.ORCH-T4646): elsewhere look again every pass.
        if (!OperatingSystem.IsWindows()) return cancel.WaitHandle.WaitOne(Every);
        if (dashboards.Count == 0 || dashboards.Any(Exited)) FindDashboards();
        var handles = new List<WaitHandle> { cancel.WaitHandle };
        foreach (var p in dashboards.Take(63))
        {
            try { handles.Add(new ProcessExit(p)); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
        }
        try { return WaitHandle.WaitAny(handles.ToArray(), UpBackstop) == 0; }
        finally { foreach (var h in handles.Skip(1)) h.Dispose(); }
    }

    private static readonly IReadOnlyList<string> UiHostProcessNames = MindAttic.SideBar.Platform.SideBarNames.Both(AppExes.UiHost);

    private void FindDashboards()
    {
        ForgetDashboards();
        try
        {
            using var me = Process.GetCurrentProcess();
            var session = me.SessionId;
            // UiHost too (M.ORCH-T4893): every frontend goes through it, so its exit is the Orchestrator's crash to wake for.
            foreach (var p in AppExes.WpfNames.Concat(UiHostProcessNames).SelectMany(Process.GetProcessesByName))
            {
                // The dashboard's mutex is Local\: only this session's copy is the one DashboardUp sees.
                try { if (p.SessionId == session && !p.HasExited) { dashboards.Add(p); continue; } }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
                p.Dispose();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
    }

    private void ForgetDashboards()
    {
        foreach (var p in dashboards) p.Dispose();
        dashboards.Clear();
    }

    private static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { return true; }
    }

    /// <summary>A process's own handle as a wait handle, signalled when it exits; the process keeps owning the handle.</summary>
    private sealed class ProcessExit : WaitHandle
    {
        public ProcessExit(Process p) =>
            SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(p.SafeHandle.DangerousGetHandle(), ownsHandle: false);
    }

    /// <summary>One look: is the dashboard down, and which sessions need a window. Returns how many viewers it started.</summary>
    public int Tick(DateTime nowUtc)
    {
        bool up;
        try { up = DashboardUp(); }
        catch (Exception) { up = true; } // unsure: never open windows over a dashboard that may be there
        var down = watch.Observe(up, nowUtc);
        Reap(nowUtc);
        if (!down)
        {
            if (wasDown) Tell(LogEventLevel.Information, "fallback viewers: the dashboard is back; the standalone viewers fold into its tabs");
            wasDown = false;
            dismissed.Clear();
            crashes.Clear();
            Forget();
            return 0;
        }
        if (!wasDown)
        {
            wasDown = true;
            saidMissing = false;
            Tell(LogEventLevel.Information, $"fallback viewers: the dashboard has been down since {watch.DownSinceUtc:HH:mm:ss}Z; each hosted CLI gets its own window");
            try { WentDown?.Invoke(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { log.Error(ex, "The chat life rafts failed; contained"); }
        }

        var sessions = Sessions();
        var since = launched.ToDictionary(p => p.Key, p => p.Value.AtUtc, StringComparer.OrdinalIgnoreCase);
        var need = NeedingWindow(sessions, HasViewer, since, dismissed, nowUtc, LaunchGrace)
            .Where(s => !crashes.TryGetValue(s.Id, out var c) || nowUtc >= c.RetryAfterUtc).ToList();
        if (need.Count == 0) return 0;
        // Each viewer is a whole WPF process: none new while RAM is short (M.ORCH-T1496); the CLIs run on without one.
        if (Memory() is { Level: > Activity.MemoryLevel.Ok }) return 0;
        if (Exe(nowUtc) is not { } path) return 0;
        var started = 0;
        foreach (var session in need)
        {
            try
            {
                var process = Launch(path, session);
                if (launched.Remove(session.Id, out var old)) old.Process?.Dispose();
                if (process is null)
                {
                    // Gone before it could be watched (M.ORCH-T1978): a crash, so backoff and MaxCrashes apply, rather than
                    // an entry Reap never sees that relaunches every LaunchGrace forever.
                    Crashed(session.Id, nowUtc, nowUtc, "had already exited when it was looked up");
                    continue;
                }
                launched[session.Id] = new Launched(nowUtc, process);
                started++;
                Tell(LogEventLevel.Information, $"fallback viewers: opened a window for {session.Title ?? session.Id} ({session.Id})");
            }
            catch (Exception ex)
            {
                // Remembered all the same, so a viewer that can't start isn't retried every second. The previous viewer's
                // process is released here too, as on a successful relaunch, rather than dropped undisposed.
                if (launched.Remove(session.Id, out var old)) old.Process?.Dispose();
                launched[session.Id] = new Launched(nowUtc, null);
                log.Error(ex, "Starting a TermViewer for {Id:l} failed", session.Id);
            }
        }
        return started;
    }

    /// <summary>Drops the viewers that exited: one that exited 0 (closed by the person, or folded) is left closed this time round;
    /// one that crashed opens again after a growing wait (M.ORCH-T974), and after <see cref="MaxCrashes"/> in a row not at all
    /// this time round, said once.</summary>
    private void Reap(DateTime nowUtc)
    {
        foreach (var (id, entry) in launched.ToList())
        {
            if (entry.Process is not { } p) continue;
            try
            {
                if (!p.HasExited) continue;
                if (p.ExitCode == 0) dismissed.Add(id);
                else Crashed(id, entry.AtUtc, nowUtc, $"exited with {p.ExitCode}");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            p.Dispose();
            launched.Remove(id);
        }
    }

    /// <summary>Counts a crash of <paramref name="id"/>'s viewer started at <paramref name="startedUtc"/>: it opens again after a
    /// growing wait, and after <see cref="MaxCrashes"/> in a row not at all this time round, said once.</summary>
    private void Crashed(string id, DateTime startedUtc, DateTime nowUtc, string how)
    {
        var count = crashes.TryGetValue(id, out var before) && nowUtc - startedUtc < StableRun ? before.Count + 1 : 1;
        if (count >= MaxCrashes)
        {
            crashes.Remove(id);
            dismissed.Add(id);
            Tell(LogEventLevel.Error, $"fallback viewers: the window for {id} crashed {count} times in a row (last: {how}); it isn't reopened until the dashboard has been back");
        }
        else
        {
            var wait = CrashDelay(count);
            crashes[id] = new Crashes(count, nowUtc + wait);
            Tell(LogEventLevel.Warning, $"fallback viewers: the window for {id} {how}; it opens again in {wait.TotalSeconds:0}s");
        }
    }

    private void Forget()
    {
        foreach (var entry in launched.Values) entry.Process?.Dispose();
        launched.Clear();
    }

    private string? Exe(DateTime nowUtc)
    {
        if (exe is not null && File.Exists(exe)) return exe;
        if (nowUtc - exeResolvedUtc < TimeSpan.FromMinutes(1)) return exe;
        exeResolvedUtc = nowUtc;
        try { exe = ResolveExe(); }
        catch (Exception ex) { log.Error(ex, "Finding the TermViewer failed"); exe = null; }
        if (exe is null && !saidMissing)
        {
            saidMissing = true;
            Tell(LogEventLevel.Warning, $"fallback viewers: no {ExeName} found (run.ps1 installs it under {FolderName}\\<version>\\); the hosted CLIs keep running without a window");
        }
        return exe;
    }

    /// <summary>The TermViewer to start: <c>%MINDATTIC_TERMVIEWER%</c>, then the newest <c>TermViewer\&lt;version&gt;\</c> under the install
    /// folder (<see cref="TermViewerInstalls"/>, as CliHost and the Gateway), then a plain <c>TermViewer\</c> there, then one beside
    /// this app (for a dev build). Null when none exists.</summary>
    public static string? DefaultExe()
    {
        var candidates = new List<string?> { Environment.GetEnvironmentVariable(ExeVariable) };
        try
        {
            var installDir = new Installer().InstallDir;
            candidates.Add(TermViewerInstalls.ResolveExe(installDir));
            candidates.Add(Path.Combine(installDir, FolderName, ExeName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        candidates.Add(Path.Combine(AppContext.BaseDirectory, FolderName, ExeName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, ExeName));
        return candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));
    }

    /// <summary>Starts a viewer of <paramref name="session"/>: <c>TermViewer --session &lt;id&gt;</c>.</summary>
    public static Process? StartViewer(string exe, TermSessionRecord session) => StartViewer(exe, session, own: false);

    /// <summary>Starts a viewer of <paramref name="session"/>: <c>TermViewer --session &lt;id&gt;</c>, with <c>--own</c> when
    /// <paramref name="own"/> (M.ORCH-T3329).</summary>
    public static Process? StartViewer(string exe, TermSessionRecord session, bool own)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
        psi.ArgumentList.Add("--session");
        psi.ArgumentList.Add(session.Id);
        if (own) psi.ArgumentList.Add("--own");
        return StartOutliving(psi);
    }

    /// <summary>The CLI's own window on <paramref name="session"/> (M.ORCH-T3329, M.ORCH-T4981): its own Windows Terminal window
    /// running <c>orchestrator attach &lt;id&gt;</c> (<see cref="OpenInTerminal"/>), one window per CLI (M.ORCH-T5111); without <c>wt.exe</c> or the CLI, or when the tab's attach never shows up, the installed
    /// <c>TermViewer --session &lt;id&gt; --own</c>. Either holds the session's viewer slot, so a second one exits at once. The
    /// process returned is the window's own (the attach, or the TermViewer): ending it closes the window, the CLI running on.
    /// Never throws; returns null (and says why) when neither could start.</summary>
    public static Process? OpenOwn(TermSessionRecord session)
    {
        try
        {
            if (OpenInTerminal(session) is { } tab) return tab;
            return DefaultExe() is { } exe ? StartViewer(exe, session, own: true) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            OrchestratorLog.For("FallbackViewers").Error(ex, "Opening {Id:l}'s own window failed; contained", session.Id);
            return null;
        }
    }

    /// <summary>How long a Windows Terminal tab has to start its <c>attach</c> before the TermViewer opens instead.</summary>
    private static readonly TimeSpan AttachWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <paramref name="session"/> in its own Windows Terminal window (M.ORCH-T4981, one per CLI since M.ORCH-T5111): <c>wt -w
    /// cli-&lt;id&gt; new-tab --title "RD: Repo" --tabColor &lt;login's colour&gt; -- orchestrator attach &lt;id&gt;</c>, the tab
    /// coloured and badged by the login's <see cref="LoginLook"/>. Returns the
    /// tab's attach process once it is running; null, having started nothing that stays, when <c>wt.exe</c> or the CLI isn't
    /// installed or the attach didn't appear within <see cref="AttachWait"/>.
    /// </summary>
    public static Process? OpenInTerminal(TermSessionRecord session)
    {
        var log = OrchestratorLog.For("FallbackViewers");
        if (WindowsTerminalExe() is not { } wt) return null;
        if (Scheduling.BranchQueue.OrchestratorExe() is not { } cli)
        {
            log.Warning("Opening {Id:l} in Windows Terminal: no orchestrator CLI is installed; the TermViewer opens it instead", session.Id);
            return null;
        }
        var look = LoginLook.ForConfigDir(string.IsNullOrWhiteSpace(session.ConfigDir) ? null : session.ConfigDir);
        if (OpenAttach(session.Id, TabTitle(look, session), look, wt, cli) is { } attach) return attach;
        log.Warning("Opening {Id:l} in Windows Terminal: its attach didn't start within {Wait}; the TermViewer opens it instead", session.Id, AttachWait);
        return null;
    }

    /// <summary>A CLI on another mesh machine in its own Windows Terminal window here (M.ORCH-T5480), as <see cref="OpenInTerminal"/>
    /// opens one of this machine's: <c>wt -w cli-&lt;machine&gt;-&lt;session&gt; new-tab … orchestrator attach
    /// &lt;machine&gt;:&lt;session&gt; --supervised</c>, titled <paramref name="title"/> and coloured by <paramref name="look"/>. The attach's
    /// process, which ends with the window; ending it never touches the CLI. Never throws; null, with why logged, when it couldn't start
    /// (the TermViewer can't stand in: it only opens this machine's CLIs).</summary>
    public static Process? OpenPeer(PeerSession peer, string title, LoginLook look)
    {
        var log = OrchestratorLog.For("FallbackViewers");
        try
        {
            if (WindowsTerminalExe() is not { } wt) { log.Warning("Opening {Id:l}: Windows Terminal isn't installed here", peer.Address); return null; }
            if (Scheduling.BranchQueue.OrchestratorExe() is not { } cli) { log.Warning("Opening {Id:l}: no orchestrator CLI is installed here", peer.Address); return null; }
            if (OpenAttach(peer.Address, title, look, wt, cli) is { } attach) return attach;
            log.Warning("Opening {Id:l} in Windows Terminal: its attach didn't start within {Wait}", peer.Address, AttachWait);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            log.Error(ex, "Opening {Id:l}'s own window failed; contained", peer.Address);
        }
        return null;
    }

    /// <summary>Opens <paramref name="target"/> (a session's id, or a peer's <see cref="PeerSession.Address"/>) in its own Windows Terminal
    /// window; its attach's process once it runs, null when it didn't within <see cref="AttachWait"/>.</summary>
    private static Process? OpenAttach(string target, string title, LoginLook look, string wt, string cli)
    {
        if (!PeerSession.IsSafeTarget(target))
        {
            OrchestratorLog.For("FallbackViewers").Warning("Opening {Id:l} refused: its id can't go on a command line", TermProtocol.LogSafeId(target));
            return null;
        }
        var processes = MindAttic.SideBar.Platform.Processes.ProcessPlatform.Current;
        var before = processes.Snapshot().Keys.ToHashSet();
        AttachClosing.Clear(target);
        var psi = new ProcessStartInfo(wt) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in AttachTabArgs(look, title, cli, target)) psi.ArgumentList.Add(a);
        // wt forks the tab into the login's window (starting Windows Terminal when it isn't up) and exits; it starts outside the
        // caller's job, so the window outlives the host that opened it, as a TermViewer does.
        Breakaway.Start(psi);
        var exe = Path.GetFileName(cli);
        var until = DateTime.UtcNow + AttachWait;
        do
        {
            Thread.Sleep(100);
            var snapshot = processes.Snapshot();
            foreach (var (pid, entry) in snapshot)
            {
                if (before.Contains(pid) || !IsCli(entry.Name, exe)) continue;
                // The supervisor's own attach child matches too: the window is the supervisor, which outlives it.
                if (snapshot.TryGetValue(entry.Parent, out var parent) && IsCli(parent.Name, exe)) continue;
                if (processes.CommandLine(pid) is not { } line || !IsAttachOf(line, target)) continue;
                if (Breakaway.TryOpen(pid) is { } attach)
                {
                    OrchestratorLog.For("FallbackViewers").Information("{Id:l} opened in its own Windows Terminal window {Window:l} (attach pid {Pid})", target, WindowName(target), pid);
                    return attach;
                }
            }
        }
        while (DateTime.UtcNow < until);
        return null;
    }

    /// <summary>The <c>wt</c> arguments for <paramref name="sessionId"/>'s own Windows Terminal window (<see cref="WindowName"/>),
    /// titled <paramref name="title"/> and coloured by <paramref name="look"/>, running <paramref name="cli"/> <c>attach &lt;id&gt;
    /// --supervised</c>, which reattaches an attach that was ended from outside (M.ORCH-T5459).</summary>
    public static IReadOnlyList<string> AttachTabArgs(LoginLook look, string title, string cli, string sessionId) =>
        ["-w", WindowName(sessionId), "new-tab", "--title", title, "--suppressApplicationTitle", "--tabColor", look.TabColor, "--", cli, "attach", sessionId, "--supervised"];

    /// <summary>The Windows Terminal window name of <paramref name="sessionId"/>'s CLI: one window per CLI, not per login, so bringing
    /// it forward always shows that CLI (owner's choice B, M.ORCH-T5111). A peer's <c>machine:session</c> is <c>cli-machine-session</c>.
    /// Throws <see cref="ArgumentException"/> for one <see cref="PeerSession.IsSafeTarget"/> refuses, so no <c>wt</c> line is ever built
    /// with it.</summary>
    public static string WindowName(string sessionId) => PeerSession.IsSafeTarget(sessionId)
        ? $"cli-{sessionId.Replace(':', '-')}"
        : throw new ArgumentException("That session id can't go on a command line.", nameof(sessionId));

    /// <summary>A CLI's tab title, as the Launcher's: the login's initials, then its repo ("RD: MindAttic.SideBar"); the session's
    /// title without a repo, as <see cref="WtTitle"/> makes it.</summary>
    public static string TabTitle(LoginLook look, TermSessionRecord session)
    {
        var name = !string.IsNullOrWhiteSpace(session.Repo) ? session.Repo! : !string.IsNullOrWhiteSpace(session.Title) ? session.Title! : session.Id;
        return WtTitle($"{look.Initials}: {name}");
    }

    /// <summary><paramref name="title"/> as a <c>wt</c> argument: <c>;</c>, which <c>wt</c> reads as its next command however it is
    /// quoted, becomes a comma, and control characters go.</summary>
    internal static string WtTitle(string title) => new([.. title.Where(c => !char.IsControl(c)).Select(c => c == ';' ? ',' : c)]);

    private static bool IsCli(string processName, string exe) =>
        processName.Equals(exe, StringComparison.OrdinalIgnoreCase)
        || Path.GetFileNameWithoutExtension(processName) is var n
           && (n.Equals(MindAttic.SideBar.Platform.SideBarNames.Cli, StringComparison.OrdinalIgnoreCase) || n.Equals(MindAttic.SideBar.Platform.SideBarNames.LegacyCli, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="commandLine"/> is <c>… attach &lt;sessionId&gt;</c>.</summary>
    internal static bool IsAttachOf(string commandLine, string sessionId)
    {
        var args = HostSessionScanner.SplitCommandLine(commandLine);
        for (var i = 1; i + 1 < args.Count; i++)
            if (args[i].Equals("attach", StringComparison.OrdinalIgnoreCase) && args[i + 1].Equals(sessionId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Windows Terminal's <c>wt.exe</c>: on PATH, else its app alias under <c>%LOCALAPPDATA%\Microsoft\WindowsApps</c>;
    /// null when it isn't installed (or off Windows).</summary>
    public static string? WindowsTerminalExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var path = Path.Combine(dir, "wt.exe");
                if (File.Exists(path)) return path;
            }
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
            return File.Exists(alias) ? alias : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A viewer window is the person's, not its starter's: it starts outside the caller's job (M.ORCH-T1691), so one
    /// opened by a command run in a hosted CLI stays up when that CLI ends. Null when it had already gone by the time it was
    /// looked up (nothing left to watch).</summary>
    private static Process? StartOutliving(ProcessStartInfo psi) => Breakaway.TryOpen(Breakaway.Start(psi).Pid);

    /// <summary>A pop-out window on <paramref name="session"/> beside the dashboard's tab (M.ORCH-T931): <c>TermViewer --session
    /// &lt;id&gt; --stay [--watch]</c>. It never folds back while the dashboard is up, since the person asked for it. Never throws;
    /// returns null (and says why) when no TermViewer is installed or it couldn't start.</summary>
    public static Process? PopOut(TermSessionRecord session, bool watchOnly)
    {
        try
        {
            if (DefaultExe() is not { } exe) return null;
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            psi.ArgumentList.Add("--session");
            psi.ArgumentList.Add(session.Id);
            psi.ArgumentList.Add("--stay");
            if (watchOnly) psi.ArgumentList.Add("--watch");
            return StartOutliving(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            OrchestratorLog.For("FallbackViewers").Error(ex, "Popping out {Id:l} failed; contained", session.Id);
            return null;
        }
    }

    private void Tell(LogEventLevel level, string line)
    {
        try
        {
            if (Say is { } say) say(level, line);
            else log.Write(level, "{Line:l}", line);
        }
        catch (Exception) { }
    }
}
