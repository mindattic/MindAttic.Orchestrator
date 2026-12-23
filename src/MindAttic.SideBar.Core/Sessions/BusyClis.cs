using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Sessions;

/// <summary>Where a Claude CLI stands for a redeploy (M.ORCH-T873).</summary>
public enum CliActivity
{
    /// <summary>Its turn has ended, nothing of its is running, and it holds no claimed ticket: done.</summary>
    Idle,

    /// <summary>Mid-turn, a subagent or a background job running, a ticket claimed, or holding on a prompt.</summary>
    Working,

    /// <summary>Its state couldn't be read or isn't recorded: never taken for idle.</summary>
    Unknown,

    /// <summary>The CLI asking (the one running the deploy): necessarily busy, and left out.</summary>
    Self,

    /// <summary>Running inside a live CliHost (M.ORCH-T928): it survives a dashboard redeploy, so it never blocks one.</summary>
    Hosted,

    /// <summary>On a <c>/goal</c> and left out because the caller asked for that (<see cref="BusyScope.SkipGoal"/>, M.ORCH-T1827).</summary>
    OnGoal,

    /// <summary>Running in its own console window, its parent chain reaching Explorer or Windows Terminal through no Orchestrator
    /// process (M.ORCH-T4632): a redeploy restarts only Orchestrator processes, so it never blocks one.</summary>
    OwnWindow,

    /// <summary>A claude.exe running an <c>auth</c> subcommand (login, logout, status), not a CLI session (M.ORCH-T5355): it keeps no
    /// session state, so it is reported as a stale login process and never blocks a redeploy. It is not killed.</summary>
    AuthCommand,
}

/// <summary>What a busy check counts (M.ORCH-T1827). The default is the redeploy gate's: hosted CLIs never count, and a claim, a
/// prompt or an unrecorded state does. <paramref name="Hosted"/>: judge a CLI in a CliHost by its real state too.
/// <paramref name="RunningOnly"/>: only work actually running counts (a turn, a subagent, a background job); a held claim, a
/// prompt waiting on the user and a CLI nobody has typed in yet are all "not working". <paramref name="SkipGoal"/>: leave out a
/// CLI on a <c>/goal</c>, which keeps itself going.</summary>
public sealed record BusyScope(bool Hosted = false, bool RunningOnly = false, bool SkipGoal = false)
{
    /// <summary>The redeploy gate's scope, and the default: hosted CLIs never count; a claim, a prompt or an unrecorded
    /// state does.</summary>
    public static readonly BusyScope Deploy = new();
}

/// <summary>One open Claude CLI as the busy check sees it: its process, repo, login, and why it counts as working or unknown.</summary>
public sealed record BusyCli(int? Pid, string Repo, string Login, string? SessionId, CliActivity Activity, IReadOnlyList<string> Why);

/// <summary>Every open Claude CLI and what the check couldn't tie to one (an unreadable state file, a subagent with no CLI).</summary>
public sealed record BusyReport(DateTime AtUtc, IReadOnlyList<BusyCli> Clis)
{
    /// <summary>The CLIs a redeploy would cut off mid-work, or can't be sure about.</summary>
    public IReadOnlyList<BusyCli> Blocking => [.. Clis.Where(c => c.Activity is CliActivity.Working or CliActivity.Unknown)];

    /// <summary>Whether nothing but idle CLIs (and the asking one) is open.</summary>
    public bool AllIdle => Blocking.Count == 0;

    /// <summary>The CLIs running in a live CliHost: unaffected by a redeploy (M.ORCH-T928).</summary>
    public IReadOnlyList<BusyCli> Hosted => [.. Clis.Where(c => c.Activity == CliActivity.Hosted)];
}

/// <summary>
/// Whether any Claude CLI on this machine is still working (M.ORCH-T873), on any login, so a redeploy (which restarts the dashboard,
/// and with it every terminal its Terminals panels host) can refuse rather than cut them off. A CLI is working while its turn runs
/// (the context gate's <c>busy</c>), while any of its subagents runs (their marks, in the global login's and every per-CLI login's
/// session-context), while a background shell it started runs (<see cref="BackgroundJobs"/>, M.ORCH-T1528), while it holds an
/// <c>/allocate</c> claim, or while it holds on a prompt (<c>asking</c>). Anything that can't
/// be read is <see cref="CliActivity.Unknown"/>, never idle. The CLI running the check (<c>MINDATTIC_CLI_PID</c>, else the
/// claude.exe it runs under) is <see cref="CliActivity.Self"/> and doesn't count.
/// </summary>
public static class BusyClis
{
    /// <summary>A Claude process found running: its id, when it started (null when unreadable), the Claude CLI above it, if any, and
    /// the live CliHost it runs under, if any (M.ORCH-T928).</summary>
    public sealed record Proc(int Pid, DateTime? StartedUtc, int? ClaudeParent, int? HostPid = null, string? OwnWindowRoot = null, bool AuthCommand = false);

    /// <summary>The processes a CLI in its own window runs under (M.ORCH-T4632): the desktop shell, or Windows Terminal.</summary>
    private static readonly string[] WindowRoots = ["explorer.exe", "WindowsTerminal.exe"];

    /// <summary>The root (Explorer or Windows Terminal) a CLI's parent chain reaches without passing through any Orchestrator
    /// process, or null (M.ORCH-T4632). Each step up is checked as <see cref="HostAncestor"/> checks it: a parent that started after
    /// its child, or whose start can't be read, ends the walk with null, so a reused pid or a dead parent is never taken for a
    /// window of its own, and such a CLI still counts.</summary>
    public static string? OwnWindowRoot(int pid, IReadOnlyDictionary<int, (int Parent, string Exe)> tree, Func<int, DateTime?>? startOf = null)
    {
        var child = pid;
        foreach (var (ancestor, exe) in ProcessTree.Ancestors(pid, tree))
        {
            if (startOf is not null && (startOf(child) is not { } childStart || startOf(ancestor) is not { } parentStart || parentStart > childStart + StartSlack))
                return null;
            var name = Path.GetFileName(exe);
            if (MindAttic.SideBar.Platform.SideBarNames.IsOurs(name)) return null;
            if (WindowRoots.Contains(name, StringComparer.OrdinalIgnoreCase)) return name;
            child = ancestor;
        }
        return null;
    }

    /// <summary>The CliHost (its pid) a process runs under: the nearest of <paramref name="hostPids"/> among its ancestors; null when
    /// none (an unhosted CLI, which a redeploy does cut off). With <paramref name="startOf"/> (when a pid's process started, null when
    /// it can't be read) each step up is checked (M.ORCH-T1006): a parent that started after its child is another process that took a
    /// dead parent's pid, so the walk ends there, and so does one whose start can't be read. Otherwise an unhosted CLI whose dead
    /// parent's pid a CliHost reused counted as hosted, and an install cut it off.</summary>
    public static int? HostAncestor(int pid, IReadOnlyDictionary<int, (int Parent, string Exe)> tree, IReadOnlySet<int> hostPids,
        Func<int, DateTime?>? startOf = null)
    {
        if (hostPids.Count == 0) return null;
        var child = pid;
        foreach (var (ancestor, _) in ProcessTree.Ancestors(pid, tree))
        {
            if (startOf is not null && (startOf(child) is not { } childStart || startOf(ancestor) is not { } parentStart || parentStart > childStart + StartSlack))
                return null;
            if (hostPids.Contains(ancestor)) return ancestor;
            child = ancestor;
        }
        return null;
    }

    /// <summary>One session's recorded state: null <see cref="Pid"/> and <see cref="Unreadable"/> when it couldn't be parsed.
    /// <see cref="EndedAskingUtc"/>: when its last turn ended by asking you something in plain text (M.ORCH-T5549), which isn't busy.
    /// <see cref="LimitStop"/>: the window its last turn stopped for. <see cref="Transcript"/>: its transcript's path.</summary>
    public sealed record State(string SessionId, int? Pid, DateTime WrittenUtc, string? Turn, DateTime? AtUtc, DateTime? AskingSinceUtc,
        string? Cwd, string? ConfigDir, bool Unreadable = false, DateTime? DecidingUtc = null, string? Goal = null, DateTime? EndedAskingUtc = null,
        LimitStop? LimitStop = null, string? Transcript = null);

    /// <summary>A running subagent mark: its agent id and the CLI it runs in (null when the mark names none or can't be read).</summary>
    public sealed record Subagent(string Agent, int? Cli, string Login);

    /// <summary>A state file written this long before its process started is a previous process's that had the same id.</summary>
    internal static readonly TimeSpan StartSlack = TimeSpan.FromSeconds(5);

    /// <summary>The CLI the asking process belongs to: <c>MINDATTIC_CLI_PID</c>, else the claude.exe it runs under.</summary>
    public static int? CallingCli() =>
        int.TryParse(Environment.GetEnvironmentVariable("MINDATTIC_CLI_PID"), out var pid) && pid > 0 ? pid : ProcessTree.ClaudeAncestor(Environment.ProcessId);

    /// <summary>Every Claude CLI on this machine now, as it stands. <paramref name="self"/> defaults to <see cref="CallingCli"/>.</summary>
    public static BusyReport Scan(int? self = null, ContextCycler? cycler = null, AccountDirs? accounts = null, JsonStore? store = null, BusyScope? scope = null)
    {
        var now = DateTime.UtcNow;
        cycler ??= new ContextCycler();
        accounts ??= new AccountDirs();
        var problems = new List<string>();
        var procs = Processes(problems);
        var states = ReadStates(cycler, problems);

        var subagents = new List<Subagent>();
        var marks = new List<(string Login, string Directory)> { ("global login", cycler.Directory) };
        try { marks.AddRange(accounts.All().Select(a => (a.Email, a.MarksDirectory))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"the per-CLI logins under {accounts.Root} couldn't be listed: {ex.Message}"); }
        foreach (var (login, dir) in marks)
            try
            {
                var c = new ContextCycler(dir) { ProjectsDir = cycler.ProjectsDir };
                subagents.AddRange(c.AliveSubagents(now).Select(a => new Subagent(a.Agent, a.Cli, login)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{login}'s subagent marks ({dir}) couldn't be read: {ex.Message}"); }

        IReadOnlyList<Assignment> claims = [];
        try { claims = [.. (store ?? new JsonStore()).LoadAssignments().Where(a => a.IsClaim)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or System.Data.Common.DbException)
        {
            problems.Add($"the /allocate claims couldn't be read: {ex.Message}");
        }

        // Background shells (M.ORCH-T1528): marked in the shared session-context, whatever login the CLI runs on.
        var background = BackgroundJobs.RunningByCli(cycler.Directory, now);

        return Judge(procs, states, subagents, claims, self ?? CallingCli(), accounts, problems, now, background, scope);
    }

    /// <summary>The judgement itself, over what <see cref="Scan"/> read (a seam for tests). <paramref name="background"/>: how many
    /// background jobs each CLI (by process id) has running (<see cref="BackgroundJobs.RunningByCli"/>).</summary>
    public static BusyReport Judge(IReadOnlyList<Proc> procs, IReadOnlyList<State> states, IReadOnlyList<Subagent> subagents,
        IReadOnlyList<Assignment> claims, int? self, AccountDirs accounts, IReadOnlyList<string> problems, DateTime nowUtc,
        IReadOnlyDictionary<int, int>? background = null, BusyScope? scope = null)
    {
        scope ??= BusyScope.Deploy;
        var clis = new List<BusyCli>();
        var live = procs.Select(p => p.Pid).ToHashSet();
        // A claude.exe started by another (a child it runs) isn't a CLI of its own: it's part of the one above it.
        foreach (var p in procs.Where(p => p.ClaudeParent is not { } parent || !live.Contains(parent)).OrderBy(p => p.Pid))
        {
            var state = states.Where(s => !s.Unreadable && s.Pid == p.Pid && (p.StartedUtc is not { } started || s.WrittenUtc >= started - StartSlack))
                .MaxBy(s => s.WrittenUtc);
            var repo = RepoOf(state?.Cwd);
            var login = LoginOf(state?.ConfigDir, accounts);
            if (p.Pid == self)
            {
                clis.Add(new BusyCli(p.Pid, repo, login, state?.SessionId, CliActivity.Self, ["the CLI running this check"]));
                continue;
            }
            if (p.AuthCommand)
            {
                clis.Add(new BusyCli(p.Pid, repo, login, null, CliActivity.AuthCommand, ["stale login process (claude auth), left out and not killed"]));
                continue;
            }
            // On a /goal it keeps itself going, so a caller waiting for "everyone is done" leaves it out (M.ORCH-T1827).
            if (scope.SkipGoal && state?.Goal is { Length: > 0 } goal)
            {
                clis.Add(new BusyCli(p.Pid, repo, login, state.SessionId, CliActivity.OnGoal, [$"on a /goal ({(goal.Length > 60 ? goal[..59] + "…" : goal).ReplaceLineEndings(" ")}), left out"]));
                continue;
            }
            // In a live CliHost it outlives the dashboard: hosted, unaffected by deploy, never blocking.
            if (!scope.Hosted && p.HostPid is { } host)
            {
                clis.Add(new BusyCli(p.Pid, repo, login, state?.SessionId, CliActivity.Hosted, [$"hosted in CliHost pid {host}, unaffected by deploy"]));
                continue;
            }
            // In its own console window it isn't the dashboard's child: a redeploy can't touch it (M.ORCH-T4632).
            if (!scope.Hosted && p.OwnWindowRoot is { } root)
            {
                clis.Add(new BusyCli(p.Pid, repo, login, state?.SessionId, CliActivity.OwnWindow, [$"in its own window (under {root}), unaffected by deploy"]));
                continue;
            }
            var why = new List<string>();
            var unknown = false;
            // Its Stop hook marks the turn busy while it decides whether to send it on (M.ORCH-T1036); a mark older than the hook's
            // timeout is a hook that was cut off, and the turn ended with it.
            if (state is { Turn: "busy" } && !ContextCycler.IsBusyTurn(state.Turn, state.DecidingUtc, nowUtc)) state = state with { Turn = "idle" };
            if (state is null)
            {
                unknown = !scope.RunningOnly;
                why.Add("no session state recorded for it (no prompt typed yet, or the context gate hook isn't installed in it)");
            }
            else if (state.Turn == "busy") why.Add("mid-turn" + Since(state.AtUtc, nowUtc));
            else if (state.Turn != "idle")
            {
                unknown = true;
                why.Add($"its turn state reads \"{state.Turn ?? "(none)"}\"");
            }
            var asks = state?.AskingSinceUtc is not null;
            if (state?.AskingSinceUtc is { } asking) why.Add("holding on a prompt for you" + Since(asking, nowUtc));
            var mine = subagents.Where(s => s.Cli == p.Pid).ToList();
            if (mine.Count > 0) why.Add($"{mine.Count} subagent(s) running");
            var jobs = background?.GetValueOrDefault(p.Pid) ?? 0;
            if (jobs > 0) why.Add($"{jobs} background job(s) running");
            var held = claims.Where(a => a.Cli == p.Pid || (state is not null && a.CliSession is not null && a.CliSession == state.SessionId))
                .Select(a => a.TicketId).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (held.Count > 0) why.Add("/allocate claims in flight: " + string.Join(", ", held));
            // A turn stopped on a prompt runs nothing; with RunningOnly neither it nor a held claim counts (M.ORCH-T1827).
            var working = scope.RunningOnly
                ? (state?.Turn == "busy" && !asks) || mine.Count > 0 || jobs > 0
                : state?.Turn == "busy" || asks || mine.Count > 0 || jobs > 0 || held.Count > 0;
            var activity = working ? CliActivity.Working : unknown ? CliActivity.Unknown : CliActivity.Idle;
            clis.Add(new BusyCli(p.Pid, repo, login, state?.SessionId, activity, why));
        }

        // What can't be tied to an open CLI is unknown, not idle: it may be an unhosted CLI's, one the process scan didn't identify.
        // It is dropped only when it is provably a hosted CLI's (or the asking one's), which the redeploy doesn't touch: an unreadable
        // state whose session is one of theirs (M.ORCH-T1042: dropped whenever every CLI the scan found was hosted, an unhosted CLI
        // the scan missed let a deploy pass; M.ORCH-T1006). A subagent mark naming no CLI can't be tied to one, so it always counts.
        var hostedSessions = clis.Where(c => c.Activity is (CliActivity.Self or CliActivity.Hosted or CliActivity.OnGoal or CliActivity.OwnWindow) && c.SessionId is { Length: > 0 })
            .Select(c => c.SessionId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in subagents.Where(s => s.Cli is null))
            clis.Add(new BusyCli(null, "?", s.Login, null, CliActivity.Unknown, [$"subagent {s.Agent} is running, and its mark names no CLI"]));
        // No CLI's start time known: every unreadable state counts (MinValue - StartSlack would throw, M.ORCH-T1084).
        var oldest = procs.Where(p => p.StartedUtc is not null).Select(p => p.StartedUtc!.Value).DefaultIfEmpty(DateTime.MinValue + StartSlack).Min();
        foreach (var s in states.Where(s => s.Unreadable && procs.Count > 0 && s.WrittenUtc >= oldest - StartSlack && !hostedSessions.Contains(s.SessionId)))
            clis.Add(new BusyCli(null, "?", "?", s.SessionId, CliActivity.Unknown, [$"session {s.SessionId}'s state couldn't be read"]));
        foreach (var problem in problems)
            clis.Add(new BusyCli(null, "?", "?", null, CliActivity.Unknown, [problem]));
        return new BusyReport(nowUtc, clis);
    }

    /// <summary>One line per CLI that blocks a redeploy: repo, login, pid and what it's doing.</summary>
    public static IReadOnlyList<string> Describe(BusyReport report) => [.. report.Blocking.Select(c =>
        $"{(c.Activity == CliActivity.Unknown ? "UNKNOWN" : "working")}: {c.Repo} ({c.Login}{(c.Pid is { } pid ? $", pid {pid}" : "")}): {string.Join("; ", c.Why)}")];

    private static string Since(DateTime? atUtc, DateTime nowUtc) =>
        atUtc is { } at && at > DateTime.MinValue && nowUtc >= at ? $" (since {Formatting.Ago(at, nowUtc)})" : "";

    private static string RepoOf(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "?";
        try { return Path.GetFileName(Path.TrimEndingDirectorySeparator(cwd)) is { Length: > 0 } name ? name : cwd; }
        catch (ArgumentException) { return cwd; }
    }

    private static string LoginOf(string? configDir, AccountDirs accounts) =>
        string.IsNullOrWhiteSpace(configDir) ? "global login" : accounts.Of(configDir)?.Email ?? configDir;

    /// <summary>Every Claude CLI process (not the Claude Desktop app, nor a claude.exe it drives as its own headless SDK session,
    /// M.ORCH-T1813), with when it started and the CLI above it.</summary>
    private static List<Proc> Processes(List<string> problems, Func<IReadOnlyList<Term.TermSessionRecord>>? hosts = null)
    {
        var found = new List<Proc>();
        IReadOnlyDictionary<int, (int Parent, string Exe)> tree;
        var hostPids = new HashSet<int>();
        try { hostPids = [.. (hosts ?? Term.TermSessions.Enumerate).Invoke().Select(t => t.HostPid)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { problems.Add($"the CliHost sessions couldn't be read: {ex.Message}"); }
        try { tree = ProcessTree.Snapshot(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { tree = new Dictionary<int, (int, string)>(); problems.Add($"the process tree couldn't be read: {ex.Message}"); }
        var commandLines = CommandLinesOf(problems);
        // When each pid's process started, read once a scan: the host walk checks each step up with it (M.ORCH-T1006).
        var starts = new Dictionary<int, DateTime?>();
        DateTime? StartOf(int pid)
        {
            if (starts.TryGetValue(pid, out var known)) return known;
            DateTime? at = null;
            try
            {
                using var proc = Process.GetProcessById(pid);
                at = proc.StartTime.ToUniversalTime();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            return starts[pid] = at;
        }
        Process[] all;
        try { all = Process.GetProcesses(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            problems.Add($"the running processes couldn't be listed: {ex.Message}");
            return found;
        }
        foreach (var p in all)
            using (p)
            {
                string name;
                try { name = p.ProcessName; }
                catch (InvalidOperationException) { continue; } // exited meanwhile
                if (!Providers.IsClaudeProcess(name)) continue;
                string? path = null;
                try { path = p.MainModule?.FileName; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                if (!IsCli(path)) continue;
                // The Claude Desktop app also drives the real CLI binary headlessly, for its own agent features, over stdio with
                // --input-format stream-json: no terminal, no interactive turn, and so no session state ever written for it. Taken
                // for a CLI of unknown state, it refused every redeploy while the app had one open, though it isn't hosted in any
                // CliHost and a dashboard restart can't touch it (M.ORCH-T1813).
                if (IsDesktopSdkSession(commandLines.GetValueOrDefault(p.Id))) continue;
                // Claude Code's own background `claude.exe daemon run` is no terminal either: no session state, no host (M.ORCH-T2093).
                if (IsDaemon(commandLines.GetValueOrDefault(p.Id))) continue;
                var authCommand = IsAuthCommand(commandLines.GetValueOrDefault(p.Id));
                DateTime? started = null;
                try { started = p.StartTime.ToUniversalTime(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                if (started is not null) starts[p.Id] = started;
                found.Add(new Proc(p.Id, started, ProcessTree.ClaudeAncestor(p.Id, tree), HostAncestor(p.Id, tree, hostPids, StartOf),
                    OwnWindowRoot(p.Id, tree, StartOf), authCommand));
            }
        return found;
    }

    /// <summary>Each session's state: its <c>.state.json</c>, or its <c>session_states</c> row when that's newer or the file won't
    /// read. A file read twice (a hook may be replacing it) and still unreadable, with no row, is <see cref="State.Unreadable"/>.</summary>
    internal static List<State> ReadStates(ContextCycler cycler, List<string> problems)
    {
        var states = new List<State>();
        if (!Directory.Exists(cycler.Directory)) return states;
        IReadOnlyDictionary<string, (string Value, DateTime WrittenUtc)> rows;
        try { rows = SessionStates.Rows(); }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException) { rows = new Dictionary<string, (string, DateTime)>(); }
        IEnumerable<string> files;
        try { files = [.. Directory.EnumerateFiles(cycler.Directory, "*" + SessionStates.Suffix)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"the session states in {cycler.Directory} couldn't be listed: {ex.Message}");
            return states;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var session = Path.GetFileName(file)[..^SessionStates.Suffix.Length];
            seen.Add(session);
            var hasRow = rows.TryGetValue(session, out var row);
            DateTime written;
            try { written = File.GetLastWriteTimeUtc(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { written = DateTime.MinValue; }
            State? state = null;
            if (!hasRow || written >= row.WrittenUtc)
                state = ReadState(file, session, written);
            if (state is null && hasRow)
                try { state = Parse(session, row.Value, row.WrittenUtc); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
            states.Add(state ?? new State(session, null, written, null, null, null, null, null, Unreadable: true));
        }
        // A row whose file is gone (deleted by hand, or not exported while the folder was held) still counts.
        foreach (var (session, row) in rows.Where(r => !seen.Contains(r.Key)))
            try { states.Add(Parse(session, row.Value, row.WrittenUtc)); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
        return states;
    }

    /// <summary>One state file, read twice when the first read caught a hook replacing it; null when it still couldn't be read.</summary>
    internal static State? ReadState(string file, string session, DateTime writtenUtc)
    {
        for (var attempt = 0; attempt < 2; attempt++)
            try { return Parse(session, ReadShared(file), writtenUtc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {
                if (attempt == 0) Thread.Sleep(100);
            }
        return null;
    }

    internal static State Parse(string session, string json, DateTime writtenUtc)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new JsonException("not an object");
        string? Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        DateTime? When(string name) => Text(name) is { } t &&
            DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var w) ? w : null;
        int? pid = r.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) && n > 0 ? n : null;
        return new State(session, pid, writtenUtc, Text("state"), When("at"), ContextCycler.IsAsking(r) ? When("asking") : null, Text("cwd"), Text("config_dir"),
            DecidingUtc: When("deciding"), Goal: Text("goal") is { } g && g.Trim().Length > 0 ? g.Trim() : null, EndedAskingUtc: When("ended_asking"),
            LimitStop: ContextCycler.LimitStopOf(r, When("at") ?? writtenUtc), Transcript: Text("transcript"));
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Polls <see cref="Scan"/> until every CLI is idle or <paramref name="timeout"/> passes; the last report either way.</summary>
    public static BusyReport WaitForIdle(TimeSpan poll, TimeSpan? timeout, Action<BusyReport>? progress, CancellationToken cancel, int? self = null, BusyScope? scope = null)
    {
        var until = timeout is { } t ? DateTime.UtcNow + t : DateTime.MaxValue;
        while (true)
        {
            var report = Scan(self, scope: scope);
            if (report.AllIdle || DateTime.UtcNow >= until || cancel.IsCancellationRequested) return report;
            progress?.Invoke(report);
            if (cancel.WaitHandle.WaitOne(poll)) return report;
        }
    }

    /// <summary>Whether a <c>claude</c> process at <paramref name="path"/> is a CLI rather than the Claude Desktop app (installed
    /// under <c>AnthropicClaude</c>, or as a Store app under <c>WindowsApps</c>). A path that couldn't be read counts as a CLI.</summary>
    internal static bool IsCli(string? path) => path is null ||
        (path.IndexOf("AnthropicClaude", StringComparison.OrdinalIgnoreCase) < 0 &&
         path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0);

    /// <summary>Whether a claude.exe's command line marks it as a headless SDK session (the Claude Desktop app's own agent
    /// features drive the CLI binary this way, over stdio): started with <c>--input-format stream-json</c>. It keeps no session
    /// state, isn't a terminal, and isn't hosted in any CliHost, so it never counts toward the busy gate (M.ORCH-T1813). A
    /// command line that couldn't be read doesn't match: never excused for a reason that couldn't be confirmed.</summary>
    internal static bool IsDesktopSdkSession(string? commandLine) => commandLine is not null &&
        commandLine.Contains("--input-format", StringComparison.OrdinalIgnoreCase) &&
        commandLine.Contains("stream-json", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a claude.exe's command line is Claude Code's background daemon (<c>daemon run</c>) or a daemon-hosted
    /// background session (<c>--bg-pty-host</c>): neither is a dashboard-hosted terminal, so neither counts toward the busy gate
    /// (M.ORCH-T2093, M.ORCH-T2094). An unreadable command line doesn't match.</summary>
    internal static bool IsDaemon(string? commandLine) => commandLine is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(commandLine, @"(\sdaemon\s+run|\s--bg-pty-host)(\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Whether a claude.exe's command line is an <c>auth</c> subcommand (<c>auth login</c>, <c>auth logout</c>,
    /// <c>auth status</c>): no terminal session and no session state, so it never counts toward the busy gate (M.ORCH-T5355). An
    /// unreadable command line doesn't match.</summary>
    internal static bool IsAuthCommand(string? commandLine) => commandLine is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(commandLine, @"^\s*(""[^""]*""|\S+)\s+auth(\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Every running claude.exe's command line, by pid (WMI); empty when it can't be read, so nothing is ever excused by
    /// a command line that wasn't actually seen.</summary>
    private static IReadOnlyDictionary<int, string> CommandLinesOf(List<string> problems)
    {
        var map = new Dictionary<int, string>();
        if (!OperatingSystem.IsWindows()) return map;
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'claude.exe'");
            using var found = searcher.Get();
            foreach (var o in found)
                using (o)
                    if (o["ProcessId"] is uint pid && o["CommandLine"] is string cmd)
                        map[(int)pid] = cmd;
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            problems.Add($"claude.exe command lines couldn't be read: {ex.Message}");
        }
        return map;
    }
}
