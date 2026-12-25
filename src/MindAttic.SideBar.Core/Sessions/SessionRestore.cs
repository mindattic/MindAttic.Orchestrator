using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MindAttic.SideBar.Sessions;

/// <summary>One terminal tab of the dashboard as it stood (M.ORCH-T862): what opened it, the Claude session its CLI was in,
/// the login it was on by then (it may have moved) and whether it was its person's chosen tab.</summary>
public sealed record RestoreTab
{
    /// <summary>What the tab was opened with, so it reopens the same: its folder, login and provider.</summary>
    public required PaneRequest Request { get; init; }

    /// <summary>The Claude session its CLI was in, when known: it reopens with <c>claude --resume</c> on it.</summary>
    public string? SessionId { get; init; }

    /// <summary>The login its CLI was on last (its email), null for the global login.</summary>
    public string? Login { get; init; }

    /// <summary>It was the tab its person's page showed: with <see cref="HostId"/>, what reselects it after a restart (M.ORCH-T1436).</summary>
    public bool Chosen { get; init; }

    /// <summary>The CliHost session its CLI ran in (M.ORCH-T928), null when it ran unhosted (in the dashboard's own process). While
    /// that host lives the dashboard reattaches the tab itself, so a restore never offers it.</summary>
    public string? HostId { get; init; }

    /// <summary>The code of the /quicksave handoff its CLI last wrote (M.ORCH-T1869): a Quick Load types <c>/quickload</c> on it.</summary>
    public string? HandoffCode { get; init; }

    /// <summary>The repos /allocate was working in its CLI when saved ("*": all), null when /allocate was off (M.ORCH-T1869).</summary>
    public IReadOnlyList<string>? Allocate { get; init; }

    /// <summary>The repos its CLI's /crossrepo named, null when it had none (M.ORCH-T1869).</summary>
    public IReadOnlyList<string>? Crossrepo { get; init; }

    /// <summary>How many subagents its CLI had running when saved (M.ORCH-T1869): their tickets are picked up again by /allocate.</summary>
    public int Subagents { get; init; }
}

/// <summary>Every terminal tab open in the dashboard, and who and what was on screen (M.ORCH-T862): rewritten whenever that
/// changes, so a crash or a kill (which can run no code) still leaves what to reopen.</summary>
public sealed record RestoreState
{
    /// <summary>The file's format version.</summary>
    public int Version { get; init; } = 1;

    /// <summary>When it was written (UTC).</summary>
    public DateTime SavedUtc { get; init; }

    /// <summary>The dashboard exited on its own (closed): nothing to offer at the next start.</summary>
    public bool Clean { get; init; }

    /// <summary>Why it was last written: "change", "exit", "crash", "upgrade"...</summary>
    public string? Reason { get; init; }

    /// <summary>The dashboard process that wrote it.</summary>
    public int Pid { get; init; }

    /// <summary>The person shown: their login tab's key (the email, "" for the global login); null when unknown.</summary>
    public string? SelectedPerson { get; init; }

    /// <summary>The tab on screen, an index into <see cref="Tabs"/>; null for none.</summary>
    public int? SelectedTab { get; init; }

    /// <summary>The tabs open when it was written, in order.</summary>
    public IReadOnlyList<RestoreTab> Tabs { get; init; } = [];

    /// <summary>Where the dashboard's window was (M.ORCH-T1510), put back at the next start; null when unknown.</summary>
    public RestoreWindow? Window { get; init; }

    /// <summary>The page a host with no panes kept as its main window's (M.ORCH-T4668), put back at the next start; null when
    /// none was.</summary>
    public Ui.Dashboard.Sessions.SessionPage? Page { get; init; }
}

/// <summary>The dashboard window's normal (unmaximized) bounds in device-independent pixels, and whether it was maximized
/// (M.ORCH-T1510).</summary>
public sealed record RestoreWindow(double Left, double Top, double Width, double Height, bool Maximized)
{
    /// <summary>Whether these bounds are usable on a virtual screen at (<paramref name="left"/>, <paramref name="top"/>) of
    /// <paramref name="width"/> x <paramref name="height"/>: a real size, and at least 100 x 50 of the window's top on screen,
    /// so a monitor unplugged since never puts it out of reach.</summary>
    public bool Fits(double left, double top, double width, double height) =>
        Width >= 200 && Height >= 150 && double.IsFinite(Left) && double.IsFinite(Top)
        && Math.Min(Left + Width, left + width) - Math.Max(Left, left) >= 100
        && Math.Min(Top + 50, top + height) - Math.Max(Top, top) >= 50;
}

/// <summary>
/// The dashboard's session-restore file (M.ORCH-T862), <c>%APPDATA%\MindAttic\MindAttic.Orchestrator\session-restore\session.json</c>:
/// written atomically (a temp file, then moved over it). Each start rotates the last run's file to <c>session.1.json</c> (and
/// so on, <see cref="Keep"/> kept), never deleting one on read, and offers to restore it when it wasn't marked clean.
/// Nothing here throws: a restore file that can't be read or written is logged and skipped.
/// </summary>
public sealed class SessionRestoreStore(string? directory = null)
{
    /// <summary>The current run's file name.</summary>
    public const string FileName = "session.json";

    /// <summary>How many earlier runs' files are kept beside the current one.</summary>
    public const int Keep = 5;

    /// <summary>Where the files are kept (<c>session-restore</c> under the live store's folder unless one is passed).</summary>
    public string Directory { get; } = directory ?? Path.Combine(Settings.JsonStore.LiveDirectory, "session-restore");

    /// <summary>The current run's file.</summary>
    public string CurrentPath => Path.Combine(Directory, FileName);

    /// <summary>The <paramref name="n"/>th run back's file, <c>session.n.json</c>.</summary>
    public string RotatedPath(int n) => Path.Combine(Directory, $"session.{n}.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly Lock gate = new();

    /// <summary><paramref name="state"/> as the file's JSON.</summary>
    public static string Serialize(RestoreState state) => JsonSerializer.Serialize(state, Json);

    /// <summary>The state in <paramref name="json"/>; null when it's JSON null.</summary>
    public static RestoreState? Deserialize(string json) => JsonSerializer.Deserialize<RestoreState>(json, Json);

    /// <summary>Writes <paramref name="state"/> as the current file: to a temp file first, then moved over it, so a crash
    /// mid-write leaves the last whole one. False (logged) when it couldn't be written.</summary>
    public bool Save(RestoreState state)
    {
        lock (gate)
        {
            string? temp = null;
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                temp = Path.Combine(Directory, $"{FileName}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp" /* each write its own temp (M.ORCH-T1969) */);
                File.WriteAllText(temp, Serialize(state), new UTF8Encoding(false));
                File.Move(temp, CurrentPath, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                try { if (temp is not null && File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                try { OrchestratorLog.For("Restore").Error(ex, "Couldn't write the session-restore file {Path:l}", CurrentPath); } catch (Exception) { }
                return false;
            }
        }
    }

    /// <summary>The current file (the last run's, at a start before <see cref="Rotate"/>); null when there's none or it can't be read.</summary>
    public RestoreState? Load() => Load(CurrentPath);

    /// <summary>The state in the file at <paramref name="path"/>; null when there's none or it can't be read.</summary>
    public static RestoreState? Load(string path)
    {
        try { return File.Exists(path) ? Deserialize(File.ReadAllText(path)) : null; }
        catch (Exception ex)
        {
            try { OrchestratorLog.For("Restore").Warning(ex, "Couldn't read the session-restore file {Path:l}", path); } catch (Exception) { }
            return null;
        }
    }

    /// <summary>Moves the current file to <c>session.1.json</c>, each older one up a number, the one past <see cref="Keep"/>
    /// dropped: so this run writes a fresh current file and the last few runs' stay. Returns the rotated file's path, or null.</summary>
    public string? Rotate()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(CurrentPath)) return null;
                if (File.Exists(RotatedPath(Keep))) File.Delete(RotatedPath(Keep));
                for (var n = Keep - 1; n >= 1; n--)
                    if (File.Exists(RotatedPath(n))) File.Move(RotatedPath(n), RotatedPath(n + 1), overwrite: true);
                File.Move(CurrentPath, RotatedPath(1), overwrite: true);
                return RotatedPath(1);
            }
            catch (Exception ex)
            {
                try { OrchestratorLog.For("Restore").Warning(ex, "Couldn't rotate the session-restore files in {Dir:l}", Directory); } catch (Exception) { }
                return null;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="state"/> (after <see cref="Unhosted"/>) has tabs to reopen: any tab after an unclean exit; after a
    /// clean one only a hosted tab (M.ORCH-T1867). Closing the dashboard never ends a CliHost CLI, so a hosted tab still in the
    /// file died afterwards, outside the dashboard: typically a Windows restart, whose window close beats SessionEnding.
    /// </summary>
    public static bool ShouldOffer(RestoreState? state) => state is { Tabs.Count: > 0 } && (!state.Clean || state.Tabs.Any(IsHosted));

    /// <summary>The tabs of <paramref name="state"/> (after <see cref="Unhosted"/>) to reopen (M.ORCH-T1867): all of them after an
    /// unclean exit; after a clean one only the hosted tabs whose host died since (in-process tabs ended with the dashboard on
    /// purpose). <see cref="RestoreState.SelectedTab"/> follows its tab, or goes when that tab was dropped.</summary>
    public static RestoreState ToReopen(RestoreState state)
    {
        if (!state.Clean) return state;
        var kept = new List<RestoreTab>();
        int? selected = null;
        for (var i = 0; i < state.Tabs.Count; i++)
        {
            if (!IsHosted(state.Tabs[i])) continue;
            if (state.SelectedTab == i) selected = kept.Count;
            kept.Add(state.Tabs[i]);
        }
        return kept.Count == state.Tabs.Count ? state : state with { Tabs = kept, SelectedTab = selected };
    }

    private static bool IsHosted(RestoreTab tab) => tab.HostId is { Length: > 0 };

    /// <summary>
    /// <paramref name="state"/> without the tabs whose CliHost still lives (M.ORCH-T928): the dashboard reattaches those, so
    /// offering them for <c>--resume</c> would run each CLI twice. What stays died with its host or was never hosted (the fallback
    /// path). <see cref="RestoreState.SelectedTab"/> follows its tab, or goes when that tab was dropped.
    /// <paramref name="hostAlive"/> says whether a session id has a live host (default: <see cref="Term.TermSessions.Get"/>) or was
    /// parked, whose sidebar row resumes it (<see cref="ParkedClis"/>, M.ORCH-T5558).
    /// </summary>
    public static RestoreState Unhosted(RestoreState state, Func<string, bool>? hostAlive = null)
    {
        hostAlive ??= id => Term.TermSessions.Get(id) is not null || ParkedClis.Get(id) is not null;
        var kept = new List<RestoreTab>();
        int? selected = null;
        for (var i = 0; i < state.Tabs.Count; i++)
        {
            var tab = state.Tabs[i];
            if (tab.HostId is { Length: > 0 } id && hostAlive(id)) continue;
            if (state.SelectedTab == i) selected = kept.Count;
            kept.Add(tab);
        }
        return kept.Count == state.Tabs.Count ? state : state with { Tabs = kept, SelectedTab = selected };
    }

    /// <summary>
    /// The request that reopens <paramref name="tab"/>: a Launcher menu pane as it was; a Claude CLI on the login it was on
    /// last, with <c>--resume &lt;session&gt;</c> (as <c>orchestrator move</c>'s Launcher restart does), or fresh in its
    /// folder when its session isn't known. The original <c>--prompt</c> is dropped either way, so a reopened CLI never
    /// sends its first prompt again. <paramref name="configDirOf"/> gives a login's <c>CLAUDE_CONFIG_DIR</c> (null: the global
    /// login's), for a CLI moved to another login since it opened; <paramref name="lookOf"/> its badge and color.
    /// </summary>
    public static PaneRequest ReopenRequest(RestoreTab tab, Func<string?, string>? configDirOf = null, Func<string?, LoginLook?>? lookOf = null)
    {
        var request = tab.Request;
        if (request.IsMenu) return request;
        // A tab built from its CliHost's record (TermPaneFile.FromRecord: a Launcher-started CLI) has only its whole command
        // line (M.ORCH-T1029): split it into its arguments, so a Launcher host command drops its --prompt and resumes like any other.
        if (request.Command is not { Count: > 0 } && request.CommandLine is { Length: > 0 } line && SplitArgs(line) is { Count: > 1 } split)
            request = request with { Command = split, CommandLine = null };
        if (request.Command is not { Count: > 0 } command) return tab.Request;
        var args = command.ToList();
        if (request.DirectClaude) return ReopenDirect(tab, request, args, configDirOf, lookOf);
        if (request.DirectProvider) return request with { Command = ReopenProvider(args) };
        var isHost = args.Count > 1 && args.Skip(1).Any(a => a.Equals("host", StringComparison.OrdinalIgnoreCase));
        if (!isHost) return tab.Request;
        RemoveOption(args, "--prompt");
        RemoveOption(args, "--resume");
        var claude = string.Equals(request.Provider, "Claude", StringComparison.OrdinalIgnoreCase);

        // Moved to another login since it opened ("Move to", the rebalancer): it reopens on the one it was on last.
        var moved = claude && configDirOf is not null &&
                    !string.Equals(AccountDirs.Normalize(tab.Login), request.Login, StringComparison.OrdinalIgnoreCase);
        if (moved)
        {
            var login = AccountDirs.Normalize(tab.Login);
            var dir = configDirOf!(login);
            var at = args.FindIndex(a => a.Equals("--config-dir", StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && at + 1 < args.Count) args[at + 1] = dir;
            else { args.Add("--config-dir"); args.Add(dir); }
            var look = lookOf?.Invoke(login is null ? null : dir);
            var title = request.Title;
            if (look is not null && request.Initials is { Length: > 0 } old && title.StartsWith(old + ":", StringComparison.Ordinal))
                title = look.Initials + title[old.Length..];
            request = request with
            {
                Title = title,
                Email = login,
                ConfigDir = login is null ? null : dir,
                Initials = look?.Initials ?? request.Initials,
                TabColor = look?.TabColor ?? request.TabColor,
            };
        }

        if (claude && tab.SessionId is { Length: > 0 } session) args.AddRange(["--resume", session]);
        return request with { Command = args };
    }

    /// <summary>Reopens a vanilla claude.exe pane (M.ORCH-T3321, <see cref="PaneRequest.DirectClaude"/>): its exe and <c>--model</c>
    /// kept, the seed prompt dropped (it is the one positional argument), <c>--resume &lt;session&gt;</c> added when the session is
    /// known. A pane moved to another login takes that login's folder, which <see cref="PaneRequest.ProcessCommandLine"/> sets.</summary>
    private static PaneRequest ReopenDirect(RestoreTab tab, PaneRequest request, List<string> args, Func<string?, string>? configDirOf, Func<string?, LoginLook?>? lookOf)
    {
        var kept = new List<string> { args[0] };
        for (var i = 1; i + 1 < args.Count; i++)
            if (args[i].Equals("--model", StringComparison.OrdinalIgnoreCase)) { kept.Add(args[i]); kept.Add(args[i + 1]); i++; }
        if (tab.SessionId is { Length: > 0 } session) kept.AddRange(["--resume", session]);
        if (configDirOf is not null && !string.Equals(AccountDirs.Normalize(tab.Login), request.Login, StringComparison.OrdinalIgnoreCase))
        {
            var login = AccountDirs.Normalize(tab.Login);
            var dir = configDirOf(login);
            var look = lookOf?.Invoke(login is null ? null : dir);
            var title = request.Title;
            if (look is not null && request.Initials is { Length: > 0 } old && title.StartsWith(old + ":", StringComparison.Ordinal))
                title = look.Initials + title[old.Length..];
            request = request with
            {
                Title = title, Email = login, ConfigDir = login is null ? null : dir,
                Initials = look?.Initials ?? request.Initials, TabColor = look?.TabColor ?? request.TabColor,
            };
        }
        return request with { Command = kept };
    }

    /// <summary>A Codex, Gemini or Kimi pane's command to reopen with (M.ORCH-T3322, <see cref="PaneRequest.DirectProvider"/>): its
    /// exe, its provider flags (every argument starting with <c>-</c>) and <c>--model</c> kept, the seed prompt (the one positional
    /// argument) dropped, so a reopened CLI never sends it again. None of them resumes a session.</summary>
    private static List<string> ReopenProvider(List<string> args)
    {
        var kept = new List<string> { args[0] };
        for (var i = 1; i < args.Count; i++)
        {
            if (args[i].Equals("--model", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count) { kept.Add(args[i]); kept.Add(args[++i]); }
            else if (args[i].StartsWith('-')) kept.Add(args[i]);
        }
        return kept;
    }

    /// <summary>A Windows command line's arguments; empty when it can't be split. Never throws.</summary>
    private static IReadOnlyList<string> SplitArgs(string commandLine)
    {
        try { return HostSessionScanner.SplitCommandLine(commandLine); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    /// <summary>The Claude session <paramref name="request"/>'s own command resumes (<c>--resume &lt;session&gt;</c>, M.ORCH-T5768);
    /// null when it resumes none.</summary>
    public static string? ResumedSession(PaneRequest request)
    {
        IReadOnlyList<string> args = request.Command is { Count: > 0 } command ? command
            : request.CommandLine is { Length: > 0 } line ? SplitArgs(line) : [];
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i].Equals("--resume", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(args[i + 1], out _)) return args[i + 1];
        return null;
    }

    /// <summary>Whether <paramref name="tab"/> reopens with <c>--resume</c> (<see cref="ReopenRequest"/>): a tab whose command
    /// isn't a Launcher host command reopens as it was started, so its session isn't resumed.</summary>
    public static bool Resumes(RestoreTab tab)
    {
        try { return ReopenRequest(tab).Command?.Contains("--resume", StringComparer.OrdinalIgnoreCase) == true; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>Removes every <paramref name="name"/> and the value after it.</summary>
    internal static void RemoveOption(List<string> args, string name)
    {
        for (var i = args.Count - 1; i >= 1; i--)
        {
            if (!args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            args.RemoveRange(i, i + 1 < args.Count ? 2 : 1);
        }
    }

    /// <summary>One line per tab, for the restore prompt and the log.</summary>
    public static IReadOnlyList<string> Describe(RestoreState state) =>
    [
        .. state.Tabs.Select(t => t.Request.IsMenu
            ? $"{t.Request.Title}: the Launcher menu"
            : $"{t.Request.Title} in {t.Request.Directory}: " + (t.SessionId is not { Length: > 0 } s ? "no session known, opens fresh"
                : Resumes(t) ? $"resumes session {s}" : $"reopens as it was started; session {s} can't be resumed from its command")),
    ];
}
