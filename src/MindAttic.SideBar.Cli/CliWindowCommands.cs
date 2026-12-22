using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MindAttic.SideBar.Platform.Processes;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Term;
using Spectre.Console;
using Spectre.Console.Cli;

/// <summary>A running CLI's own window (M.ORCH-T4982): whether one is shown, the process that is the window (its
/// <c>orchestrator attach</c> in a Windows Terminal tab, or its TermViewer), and the process owning the top-level window it sits
/// in (Windows Terminal for a tab, the TermViewer itself).</summary>
internal sealed record CliWindowState(bool Shown, int? Pid, int? WindowPid);

/// <summary>
/// The one contract SideBar, the Launcher and scripts use for a CLI's own window (M.ORCH-T4982, story M.ORCH-T4962): <c>orchestrator
/// clis show|hide|focus|stop &lt;session&gt;</c>, <c>clis --json</c>'s window state and <c>start --window</c>. Each asks UiHost first
/// (<c>cmd.cli.visible</c>, <c>cmd.cli.focus</c>), so the window it opens is the one its sidebar knows, and does it here when UiHost
/// isn't running or doesn't answer: the window opens through <see cref="FallbackViewers.OpenOwn"/> (a tab in the login's Windows
/// Terminal window running <c>orchestrator attach</c>, or the TermViewer), and is found again by its command line, since the slot
/// mutex (<see cref="TermViewerSlot"/>) says only that one is shown.
/// </summary>
internal static partial class CliWindows
{
    /// <summary>How long a call to UiHost gets before the work is done here instead.</summary>
    private static readonly TimeSpan UiHostWait = TimeSpan.FromSeconds(10);

    /// <summary>How long a window opened or closed has to take or let go of its session's viewer slot.</summary>
    private static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(3);

    /// <summary>The live CliHost session <paramref name="target"/> names: its id or the start of one (as <c>term list</c> shows),
    /// else a repo only one session runs in, else the pid of its host or of a process under it (the CLI's, as <c>clis</c> lists).</summary>
    internal static (TermSessionRecord? Session, string? Error) Resolve(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return (null, "Name the CLI: its session id (orchestrator term list), its repo or its pid (orchestrator clis).");
        var (session, error) = DockTarget.Resolve(target);
        if (session is not null) return (session, null);
        var live = TermSessions.Enumerate();
        var byRepo = live.Where(s => string.Equals(s.Repo, target.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (byRepo.Count == 1) return (byRepo[0], null);
        if (byRepo.Count > 1) return (null, $"{byRepo.Count} CLIs run in {target.Trim()}: name one by its session id (orchestrator clis --json lists them).");
        if (int.TryParse(target.Trim(), out var pid) && pid > 0)
        {
            var processes = ProcessPlatform.Current.Snapshot();
            if (live.FirstOrDefault(s => s.HostPid == pid || ProcessPlatform.TreeOf(processes, s.HostPid).Contains(pid)) is { } owner) return (owner, null);
        }
        return (null, error);
    }

    /// <summary>Every open CLI window on this machine, by the session id it shows, among <paramref name="sessions"/>.</summary>
    internal static IReadOnlyDictionary<string, CliWindowState> States(IReadOnlyList<TermSessionRecord> sessions)
    {
        var found = Find(sessions);
        var states = new Dictionary<string, CliWindowState>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sessions)
            states[s.Id] = found.TryGetValue(s.Id, out var w) ? w : new CliWindowState(TermViewerSlot.IsHeld(s.Id), null, null);
        return states;
    }

    /// <summary><paramref name="session"/>'s window as it is now.</summary>
    internal static CliWindowState StateOf(TermSessionRecord session) => States([session])[session.Id];

    /// <summary>The window processes for <paramref name="sessions"/>: a CLI process running <c>attach &lt;id&gt;</c>, or a TermViewer
    /// on <c>--session &lt;id&gt;</c>, where the id may be the start of one; each with the process owning its top-level window.</summary>
    private static Dictionary<string, CliWindowState> Find(IReadOnlyList<TermSessionRecord> sessions)
    {
        var result = new Dictionary<string, CliWindowState>(StringComparer.OrdinalIgnoreCase);
        if (sessions.Count == 0) return result;
        var platform = ProcessPlatform.Current;
        var processes = platform.Snapshot();
        var viewerNames = MindAttic.SideBar.Platform.SideBarNames.Both(Path.GetFileNameWithoutExtension(FallbackViewers.ExeName));
        foreach (var (pid, entry) in processes)
        {
            if (pid == Environment.ProcessId) continue;
            var name = Path.GetFileNameWithoutExtension(entry.Name);
            var viewer = viewerNames.Contains(name, StringComparer.OrdinalIgnoreCase);
            var cli = name.Equals(MindAttic.SideBar.Platform.SideBarNames.Cli, StringComparison.OrdinalIgnoreCase)
                || name.Equals(MindAttic.SideBar.Platform.SideBarNames.CliAlias, StringComparison.OrdinalIgnoreCase);
            if (!viewer && !cli) continue;
            if (platform.CommandLine(pid) is not { } line) continue;
            var match = (viewer ? ViewerArg() : AttachArg()).Match(line);
            if (!match.Success) continue;
            var token = match.Groups["id"].Value;
            var session = sessions.FirstOrDefault(s => s.Id.Equals(token, StringComparison.OrdinalIgnoreCase))
                ?? (token.Length >= 6 ? sessions.SingleOrDefault(s => s.Id.StartsWith(token, StringComparison.OrdinalIgnoreCase)) : null);
            if (session is null) continue;
            // A supervised attach's own attach child (M.ORCH-T5459): the window is the supervisor.
            if (result.TryGetValue(session.Id, out var had) && had.Pid is { } held && entry.Parent == held) continue;
            result[session.Id] = new CliWindowState(true, pid, WindowOwner(pid, processes));
        }
        return result;
    }

    [GeneratedRegex(@"(^|\s)attach\s+""?(?<id>[^\s""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AttachArg();

    [GeneratedRegex(@"--session\s+""?(?<id>[^\s""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ViewerArg();

    /// <summary>The process owning <paramref name="pid"/>'s top-level window: itself (a TermViewer, or an attach in its own console),
    /// else the nearest ancestor with one (Windows Terminal, for a tab); null when none has one.</summary>
    private static int? WindowOwner(int pid, IReadOnlyDictionary<int, ProcessEntry> processes)
    {
        var at = pid;
        for (var depth = 0; depth < 4 && at > 0; depth++)
        {
            if (processes.TryGetValue(at, out var entry) && entry.Name.StartsWith("explorer", StringComparison.OrdinalIgnoreCase)) return null;
            if (MainWindow(at) != IntPtr.Zero) return at;
            if (!processes.TryGetValue(at, out entry) || entry.Parent == at) return null;
            at = entry.Parent;
        }
        return null;
    }

    private static IntPtr MainWindow(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.MainWindowHandle;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException) { return IntPtr.Zero; }
    }

    /// <summary>Calls <paramref name="method"/> on UiHost and answers its boolean result; null when UiHost isn't running, doesn't
    /// answer in time, or refuses (an older UiHost without the method), so the caller does it here.</summary>
    private static bool? AskUiHost(string method, JsonObject parameters)
    {
        try
        {
            using var limit = new CancellationTokenSource(UiHostWait);
            var answer = MindAttic.SideBar.Chats.UiHostDirect.CallAsync(method, parameters, cancel: limit.Token).GetAwaiter().GetResult();
            return answer is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Opens <paramref name="session"/>'s own window when it has none; with <paramref name="tabWait"/>, a CLI started a
    /// moment ago is given that long to show up as UiHost's tab first. Whether it is shown now, and how.</summary>
    internal static (bool Shown, string How) Show(TermSessionRecord session, TimeSpan? tabWait = null)
    {
        if (StateOf(session).Shown) return (true, "its window was already open");
        var until = DateTime.UtcNow + (tabWait ?? TimeSpan.Zero);
        while (true)
        {
            var asked = AskUiHost("cmd.cli.visible", new JsonObject { ["tabId"] = session.Id, ["visible"] = true });
            if (asked == true) return (true, "UiHost opened its window");
            if (asked is null || DateTime.UtcNow >= until) break;
            Thread.Sleep(500);
        }
        if (StateOf(session).Shown) return (true, "its window is open");
        if (FallbackViewers.OpenOwn(session) is not { } window) return (false, "neither a Windows Terminal tab nor a TermViewer could start (the FallbackViewers log says why)");
        using (window)
        {
            var slot = DateTime.UtcNow + SlotWait;
            while (!TermViewerSlot.IsHeld(session.Id) && !Exited(window) && DateTime.UtcNow < slot) Thread.Sleep(50);
            return Exited(window) ? (false, "its window opened and closed at once") : (true, "its window is open");
        }
    }

    /// <summary>Closes <paramref name="session"/>'s own window, the CLI running on headless. Whether it is closed now.</summary>
    internal static bool Hide(TermSessionRecord session)
    {
        AskUiHost("cmd.cli.visible", new JsonObject { ["tabId"] = session.Id, ["visible"] = false });
        if (StateOf(session) is { Pid: { } pid }) Close(session.Id, pid);
        var freed = DateTime.UtcNow + SlotWait;
        while (TermViewerSlot.IsHeld(session.Id) && DateTime.UtcNow < freed) Thread.Sleep(50);
        return !StateOf(session).Shown;
    }

    /// <summary>Closes <paramref name="sessionId"/>'s window process <paramref name="pid"/> on purpose
    /// (<see cref="AttachClosing.End"/>). The CLI's host is never touched.</summary>
    private static void Close(string sessionId, int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            AttachClosing.End(sessionId, p, "clis window close");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    /// <summary>Brings <paramref name="session"/>'s own window forward, opening it first when it has none. Whether it is in front.</summary>
    internal static (bool Ok, string How) Focus(TermSessionRecord session)
    {
        if (AskUiHost("cmd.cli.focus", new JsonObject { ["tabId"] = session.Id }) == true) return (true, "UiHost brought its window forward");
        if (!StateOf(session).Shown && Show(session) is { Shown: false } notShown) return (false, notShown.How);
        if (!OperatingSystem.IsWindows()) return (false, "bringing a window forward works on Windows only");
        var until = DateTime.UtcNow + SlotWait;
        while (true)
        {
            if (StateOf(session) is { WindowPid: { } owner } && MainWindow(owner) is var handle && handle != IntPtr.Zero)
                return Bring(handle) ? (true, "its window is in front") : (false, "Windows didn't let its window come forward");
            if (DateTime.UtcNow >= until) return (false, "its window is open but has no top-level window to bring forward");
            Thread.Sleep(200);
        }
    }

    private static bool Bring(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, 9 /* SW_RESTORE */);
        if (SetForegroundWindow(window) && GetForegroundWindow() == window) return true;
        // The foreground lock refused it: SwitchToThisWindow is what Alt+Tab uses, and isn't refused.
        SwitchToThisWindow(window, true);
        Thread.Sleep(100);
        return GetForegroundWindow() == window;
    }

    /// <summary>Asks the daemon to end <paramref name="session"/>'s CLI and its host (engine.cli.stop, as a tab's X does,
    /// M.ORCH-T5105), and closes its window with it. The daemon's answer.</summary>
    internal static MindAttic.SideBar.Engine.Contract.EngineCliStopped Stop(TermSessionRecord session)
    {
        var window = StateOf(session).Pid;
        if (window is not null) AttachClosing.Mark(session.Id);
        var stopped = MindAttic.SideBar.Engine.EngineDirect.StopCli(session.Id);
        if (!stopped.Ok)
        {
            AttachClosing.Clear(session.Id);
            return stopped;
        }
        // The attach or TermViewer ends itself once the host is gone; one still up a moment later is closed.
        if (window is { } pid)
        {
            Thread.Sleep(1000);
            Close(session.Id, pid);
        }
        return stopped;
    }

    /// <summary><c>clis --json</c>: the roster as before, each CLI with its CliHost session (or null, one outside a CliHost) and
    /// its window, then every CliHost session on this machine with its window.</summary>
    internal static string RosterJson(CliRosterFile roster)
    {
        var sessions = TermSessions.Enumerate();
        var states = States(sessions);
        var owners = OwnerSessions(sessions);
        var clis = new JsonArray();
        foreach (var row in roster.Clis)
        {
            var node = JsonSerializer.SerializeToNode(row)!.AsObject();
            var owner = owners(row.Pid);
            node["TermSession"] = owner?.Id;
            node["Window"] = owner is null ? null : WindowNode(states[owner.Id]);
            clis.Add(node);
        }
        var list = new JsonArray();
        foreach (var s in sessions)
            list.Add(new JsonObject
            {
                ["Id"] = s.Id, ["Repo"] = s.Repo, ["Login"] = s.Login ?? s.Account, ["HostPid"] = s.HostPid, ["State"] = s.State,
                ["Window"] = WindowNode(states[s.Id]),
            });
        var root = new JsonObject { ["WrittenUtc"] = roster.WrittenUtc, ["Clis"] = clis, ["Sessions"] = list };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The table's Window cell for the CLI with <paramref name="pid"/>: shown, hidden, or blank outside a CliHost.</summary>
    internal static Func<int, string> WindowCells()
    {
        var sessions = TermSessions.Enumerate();
        var states = States(sessions);
        var owners = OwnerSessions(sessions);
        return pid => owners(pid) is { } s ? (states[s.Id].Shown ? "[green]shown[/]" : "[grey]hidden[/]") : "";
    }

    /// <summary>The CliHost session whose host <paramref name="pid"/> is or runs under.</summary>
    private static Func<int, TermSessionRecord?> OwnerSessions(IReadOnlyList<TermSessionRecord> sessions)
    {
        var processes = ProcessPlatform.Current.Snapshot();
        var trees = sessions.Select(s => (s, Tree: ProcessPlatform.TreeOf(processes, s.HostPid).ToHashSet())).ToList();
        return pid => trees.FirstOrDefault(t => t.Tree.Contains(pid)).s;
    }

    private static JsonObject WindowNode(CliWindowState w) => new() { ["Shown"] = w.Shown, ["Pid"] = w.Pid, ["WindowPid"] = w.WindowPid };

    private static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

#pragma warning disable SYSLIB1054 // LibraryImport needs AllowUnsafeBlocks, which this project doesn't turn on
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool altTab);
#pragma warning restore SYSLIB1054
}

/// <summary>A CLI the window verbs act on (M.ORCH-T4982).</summary>
internal sealed class CliWindowSettings : CommandSettings
{
    [CommandArgument(0, "<SESSION>")]
    [Description("The CLI: its session id or the start of one (orchestrator term list, clis --json), its repo, or its pid.")]
    public string Session { get; init; } = "";
}

/// <summary>The window verbs' shared shape: resolve the CLI, act, say what happened. Exit 0 done, 1 no such CLI, 2 it couldn't.</summary>
internal abstract class CliWindowCommand : Command<CliWindowSettings>
{
    public override int Execute(CommandContext context, CliWindowSettings settings)
    {
        var (session, error) = CliWindows.Resolve(settings.Session);
        if (session is null) { AnsiConsole.MarkupLine($"[red]{Markup.Escape(error ?? "No such CLI.")}[/]"); return 1; }
        var (ok, line) = Act(session);
        var name = session.Repo ?? session.Title ?? session.Id;
        AnsiConsole.MarkupLine(ok ? $"{Markup.Escape(name)}: {Markup.Escape(line)}." : $"[red]{Markup.Escape(name)}: {Markup.Escape(line)}.[/]");
        return ok ? 0 : 2;
    }

    protected abstract (bool Ok, string Line) Act(TermSessionRecord session);
}

/// <summary><c>orchestrator clis show &lt;session&gt;</c>: opens the CLI's own window (a tab in its login's Windows Terminal window).</summary>
internal sealed class ClisShowCommand : CliWindowCommand
{
    protected override (bool Ok, string Line) Act(TermSessionRecord session) => CliWindows.Show(session);
}

/// <summary><c>orchestrator clis hide &lt;session&gt;</c>: closes the CLI's own window; the CLI runs on headless.</summary>
internal sealed class ClisHideCommand : CliWindowCommand
{
    protected override (bool Ok, string Line) Act(TermSessionRecord session) =>
        CliWindows.Hide(session) ? (true, "its window is closed; the CLI runs on headless") : (false, "its window is still open");
}

/// <summary><c>orchestrator clis focus &lt;session&gt;</c>: brings the CLI's own window forward, opening it when none is.</summary>
internal sealed class ClisFocusCommand : CliWindowCommand
{
    protected override (bool Ok, string Line) Act(TermSessionRecord session) => CliWindows.Focus(session);
}

/// <summary><c>orchestrator clis stop &lt;session&gt;</c>: ends the CLI and its CliHost, its window closing with it.</summary>
internal sealed class ClisStopCommand : CliWindowCommand
{
    protected override (bool Ok, string Line) Act(TermSessionRecord session) =>
        CliWindows.Stop(session) is { Ok: false } refused ? (false, refused.Message) : (true, "the CLI and its host are ended");
}
