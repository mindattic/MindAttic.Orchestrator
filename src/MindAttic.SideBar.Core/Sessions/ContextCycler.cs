using System.Globalization;
using System.Text.Json;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Sessions;

/// <summary>A session's context fill (saved by the statusline) and turn state (saved by the context gate hook).</summary>
public sealed record SessionContext(string SessionId, string? Cwd, double Percent, bool Idle, DateTime TurnUtc)
{
    /// <summary>The Claude CLI process the session runs in (recorded by the context gate), for typing into a plain terminal.</summary>
    public int? Pid { get; init; }

    /// <summary>The condition of a <c>/goal</c> running in the session (the context gate records it, <c>/goal clear</c> ends it); null when none.</summary>
    public string? Goal { get; init; }

    /// <summary>The window this session's last turn stopped for (the context gate's <c>limit_stop</c>, at its stop), and when that window resets; null when it isn't waiting on one.</summary>
    public LimitStop? LimitStop { get; init; }

    /// <summary>When this session's last turn ended by asking you something in plain text (the context gate's <c>ended_asking</c>,
    /// M.ORCH-T5549); null when it didn't, or once the next prompt answers it.</summary>
    public DateTime? EndedAskingUtc { get; init; }

    /// <summary>The agent the session's CLI runs as (its <c>session_states</c> value's <c>"agent"</c>, the CLI's MINDATTIC_AGENT_ID:
    /// M.ORCH-T1743), which its mail is addressed to (M.ORCH-T1745); null when it was started without one.</summary>
    public string? Agent { get; init; }
}

/// <summary>A turn that ended held by a window: which one (<c>5-hour</c> or <c>weekly</c>), when it resets, and when it stopped.</summary>
public sealed record LimitStop(string Window, DateTime UntilUtc, DateTime StoppedUtc);

/// <summary>
/// Reads what the context gate records about each session (its context fill, turn state, CLI process, /goal) and the
/// marks it keeps (subagents, /allocate, /crossrepo, /pacing off, keep-going). It never types into a session.
/// </summary>
public sealed class ContextCycler(string? directory = null)
{
    /// <summary>The context gate's session-context folder (<c>~\.claude\session-context</c> unless one is passed).</summary>
    public string Directory { get; } = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "session-context");

    /// <summary>Every session the context gate has a statusline or state file for; empty when the folder doesn't exist.</summary>
    public IEnumerable<SessionContext> Load()
    {
        // Each of dozens of callers read every state file each time, ~54 reads a second of each of 500+ files (M.ORCH-T5531):
        // one reading is shared by every caller in the process for ActivityTunables.ContextLoadCache.
        var key = Path.GetFullPath(Directory);
        var now = DateTime.UtcNow;
        // Not keyed to the folder's time: every CLI's hook rewrites its state file each tool call, so that changed constantly.
        if (LoadCache.TryGetValue(key, out var hit) && now - hit.AtUtc < ActivityTunables.ContextLoadCache) return hit.Sessions;
        var sessions = LoadFresh();
        LoadCache[key] = (now, sessions);
        return sessions;
    }

    /// <summary>One shared reading per folder: when it was taken and what it found.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime AtUtc, IReadOnlyList<SessionContext> Sessions)> LoadCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Drops the shared reading, so the next <see cref="Load"/> reads the files again.</summary>
    public static void ForgetLoaded()
    {
        LoadCache.Clear();
        WrittenCache.Clear();
    }

    /// <summary>Each state file's write time, as last stat'ed, for <see cref="WrittenUtc"/>: sorting CLIs by their newest session
    /// stat'ed every state file on every call (M.ORCH-T5531).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime AtUtc, DateTime WrittenUtc)> WrittenCache =
        new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<SessionContext> LoadFresh()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var rows = SessionStates.Rows();
        // One listing gives every file's time and size: Read asks it instead of opening each file to ask whether it exists and
        // when it was written, and a file unchanged since the last reading isn't opened again (M.ORCH-T5531).
        Dictionary<string, FileInfo> listing;
        try { listing = new DirectoryInfo(Directory).EnumerateFiles("*.json").ToDictionary(f => f.FullName, StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        // A session that hasn't drawn its statusline yet has only the hook's state file.
        return listing.Values.Select(f => f.Name)
            .Select(n => n.EndsWith(".state.json", StringComparison.OrdinalIgnoreCase) ? n[..^".state.json".Length] : n[..^".json".Length])
            .Distinct(StringComparer.Ordinal)
            .Select(id => Read(id, rows, listing))
            .OfType<SessionContext>()
            .ToList();
    }

    /// <summary>The session a CLI is in now: its newest. A CLI that ran /clear keeps the state files of the sessions before,
    /// all with its process id, and the first of those by file name is any of them.</summary>
    public string? LatestSessionOf(int pid) => Load().Where(s => s.Pid == pid).MaxBy(Newest)?.SessionId;

    /// <summary>When the context gate last wrote the session's state, its start included (1601 when it's gone since).</summary>
    public DateTime WrittenUtc(string sessionId)
    {
        var path = Path.Combine(Directory, sessionId + ".state.json");
        var now = DateTime.UtcNow;
        if (WrittenCache.TryGetValue(path, out var hit) && now - hit.AtUtc < ActivityTunables.ContextLoadCache) return hit.WrittenUtc;
        if (WrittenCache.Count > 4096) WrittenCache.Clear();
        var written = File.GetLastWriteTimeUtc(path);
        WrittenCache[path] = (now, written);
        return written;
    }

    /// <summary>The sort key of a CLI's newest session: when its state was written, then its last turn. A session /clear just
    /// started has had no turn, so the turn alone picks the one before it.</summary>
    public (DateTime Written, DateTime Turn) Newest(SessionContext s) => (WrittenUtc(s.SessionId), s.TurnUtc);

    /// <summary>Each CLI's login, by process id: the config folder its newest session runs under (<see cref="OnOwnLogin"/>),
    /// null on the global login (M.ORCH-T674).</summary>
    public Func<int, string?> LoginOfCli()
    {
        var own = OnOwnLogin();
        var newest = Load().Where(s => s.Pid is not null).GroupBy(s => s.Pid!.Value)
            .ToDictionary(g => g.Key, g => g.MaxBy(Newest)!.SessionId);
        return pid => newest.TryGetValue(pid, out var session) && own.TryGetValue(session, out var dir)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) : null;
    }

    internal SessionContext? Read(string sessionId, IReadOnlyDictionary<string, (string Value, DateTime WrittenUtc)>? rows = null,
        IReadOnlyDictionary<string, FileInfo>? listing = null)
    {
        try
        {
            var context = Path.Combine(Directory, sessionId + ".json");
            var state = Path.Combine(Directory, sessionId + ".state.json");
            FileInfo? contextInfo = null, stateInfo = null;
            var hasContext = listing is null ? File.Exists(context) : listing.TryGetValue(Path.GetFullPath(context), out contextInfo);
            var hasState = listing is null ? File.Exists(state) : listing.TryGetValue(Path.GetFullPath(state), out stateInfo);
            if (!hasContext && !hasState) return null;
            string Text(string path, FileInfo? info) => info is null ? ReadShared(path) : ReadListed(path, info);
            double percent = 0;
            string? cwd = null;
            if (hasContext)
            {
                // The statusline rewrites this every redraw; a read that catches it mid-write mustn't drop the session's
                // state file (its pid and busy state) with it, so it fails on its own and leaves 0% and no cwd.
                try
                {
                    using var c = JsonDocument.Parse(Text(context, contextInfo));
                    percent = c.RootElement.TryGetProperty("used_percentage", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0;
                    cwd = c.RootElement.TryGetProperty("cwd", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                {
                    percent = 0;
                    cwd = null;
                }
            }
            bool idle = false;
            int? pid = null;
            string? goal = null;
            LimitStop? limitStop = null;
            string? agent = null;
            DateTime? endedAsking = null;
            var turn = DateTime.MinValue;
            // The session_states row or the exported file, whichever was written later, as the hooks read it; the file read
            // shared (a hook may be writing it), and a read that fails falls back on the row rather than dropping the session,
            // which kept the wakers from seeing that this CLI's current session is busy (M.ORCH-T539). With neither readable
            // the session stays, busy.
            JsonDocument? t = null;
            var hasRow = (rows ?? SessionStates.Rows()).TryGetValue(sessionId, out var row);
            try
            {
                if (hasState && (!hasRow || (stateInfo?.LastWriteTimeUtc ?? File.GetLastWriteTimeUtc(state)) >= row.WrittenUtc)) t = JsonDocument.Parse(Text(state, stateInfo));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            if (t is null && hasRow)
                try { t = JsonDocument.Parse(row.Value); }
                catch (JsonException) { }
            using var stateDoc = t;
            if (t is not null)
            {
                // A busy state whose Stop hook was cut off after its deciding save (a deciding mark past DecidingLife) is idle
                // here too, as BusyClis and LiveSessions read it, so the wakers and Allocate.ByHand don't wait on it (M.ORCH-T1048).
                var stateName = t.RootElement.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null;
                idle = stateName == "idle" || (stateName == "busy" && !IsBusyTurn(stateName, DecidingOf(t.RootElement), DateTime.UtcNow));
                if (t.RootElement.TryGetProperty("at", out var at) &&
                    DateTime.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
                    turn = when;
                // A malformed number (a fraction, out of range) skips the field rather than throwing past the catch (bughunt 2026-10-27).
                if (t.RootElement.TryGetProperty("pid", out var pp) && pp.ValueKind == JsonValueKind.Number && pp.TryGetInt32(out var p)) pid = p;
                if (t.RootElement.TryGetProperty("goal", out var g) && g.ValueKind == JsonValueKind.String) goal = g.GetString();
                if (t.RootElement.TryGetProperty("agent", out var ag) && ag.ValueKind == JsonValueKind.String) agent = Term.AgentIds.Normalize(ag.GetString());
                if (t.RootElement.TryGetProperty("ended_asking", out var ea) && ea.ValueKind == JsonValueKind.String &&
                    DateTime.TryParse(ea.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var asked)) endedAsking = asked;
                if (cwd is null && t.RootElement.TryGetProperty("cwd", out var tc) && tc.ValueKind == JsonValueKind.String) cwd = tc.GetString();
                limitStop = LimitStopOf(t.RootElement, turn);
            }
            return new SessionContext(sessionId, cwd, percent, idle, turn) { Pid = pid, Goal = goal, LimitStop = limitStop, Agent = agent, EndedAskingUtc = endedAsking };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The window a state's last turn stopped for (its <c>limit_stop</c>); null when it has none. <paramref name="turn"/>:
    /// when the turn ended, for a stop that doesn't say when.</summary>
    internal static LimitStop? LimitStopOf(JsonElement state, DateTime turn)
    {
        if (!state.TryGetProperty("limit_stop", out var ls) || ls.ValueKind != JsonValueKind.Object ||
            !ls.TryGetProperty("until", out var u) || u.ValueKind != JsonValueKind.Number
            || !u.TryGetDouble(out var untilSeconds) || untilSeconds is not (>= 0 and < MaxUnixSeconds)) return null;
        var stopped = ls.TryGetProperty("at", out var sa) && sa.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(sa.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var s) ? s : turn;
        return new LimitStop(ls.TryGetProperty("window", out var lw) && lw.ValueKind == JsonValueKind.String ? lw.GetString()! : "5-hour",
            DateTime.UnixEpoch.AddSeconds(untilSeconds), stopped);
    }

    /// <summary>The last whole second DateTime holds past the Unix epoch, 9999-12-31 (bughunt 2026-10-27).</summary>
    private const double MaxUnixSeconds = 253_402_300_799;

    /// <summary>The text of each listed file as last read, with the time and size it had then.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime WrittenUtc, long Length, string Text)> TextCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every <c>*.state.json</c> in <paramref name="dir"/> with its time and size from one listing (empty when it can't be
    /// listed); read each with <see cref="ReadListed(FileInfo)"/>, so an unchanged one isn't opened again (M.ORCH-T5531).</summary>
    internal static IReadOnlyList<FileInfo> ListStates(string dir)
    {
        try { return System.IO.Directory.Exists(dir) ? [.. new DirectoryInfo(dir).EnumerateFiles("*" + SessionStates.Suffix)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>A listed file's text, read again only when its time or size moved since the last read.</summary>
    internal static string ReadListed(FileInfo info) => ReadListed(info.FullName, info);

    /// <summary>A listed file's text: the copy last read while its time and size are what the listing shows, else read again.</summary>
    private static string ReadListed(string path, FileInfo info)
    {
        if (TextCache.TryGetValue(path, out var hit) && hit.WrittenUtc == info.LastWriteTimeUtc && hit.Length == info.Length) return hit.Text;
        if (TextCache.Count > 4096) TextCache.Clear();
        var text = ReadShared(path);
        TextCache[path] = (info.LastWriteTimeUtc, info.Length, text);
        return text;
    }

    /// <summary>Reads a file another process may hold open for writing.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Where the context gate marks each running subagent (SubagentStart writes its CLI's process id, SubagentStop removes it).</summary>
    public string SubagentDirectory => Path.Combine(Directory, "subagents");

    /// <summary>A subagent mark older than this is a stop that never came (the CLI was killed mid-run).</summary>
    public static TimeSpan SubagentMarkLife => SessionTimings.SubagentMarkLife;

    /// <summary>A subagent whose own transcript hasn't been written for this long has stopped, whether or not its
    /// SubagentStop came (M.ORCH-T114). Longer than the quietest a live one gets: a tool call held by the pace gate
    /// (up to 5 minutes) and then running to the Bash tool's 10-minute limit writes nothing in between.</summary>
    public static TimeSpan SubagentIdleLife => SessionTimings.SubagentIdleLife;

    /// <summary>Where Claude Code keeps transcripts, to tell when a subagent's own has gone quiet.</summary>
    public string ProjectsDir { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    /// <summary>Subagents running now across every CLI: marks whose CLI is still running and that aren't stale.</summary>
    public int Subagents() => Subagents(out _);

    /// <param name="seenThrough">The last-write time of the newest mark this count saw (counted or not); null when it saw
    /// none. The gates add only marks newer than it to the count, so none the count already saw is counted twice
    /// (M.ORCH-T320: they compared against rl-status.json's timestamp, cut to whole seconds and up to a minute old).</param>
    public int Subagents(out DateTime? seenThrough)
    {
        seenThrough = null;
        if (!System.IO.Directory.Exists(SubagentDirectory)) return 0;
        var now = DateTime.UtcNow;
        var count = 0;
        foreach (var f in SubagentMarks())
        {
            // A mark deleted since it was listed reads as 1601: it's gone, so it's nothing to see.
            if (File.GetLastWriteTimeUtc(f) is var at && at > DateTime.UnixEpoch && (seenThrough is null || at > seenThrough))
                seenThrough = at;
            if (SubagentAlive(f, now, idle: true)) count++;
        }
        return count;
    }

    /// <summary>The files in the session-context folder; none when it is gone or goes while it is listed.</summary>
    private List<string> DirectoryFiles(string pattern = "*")
    {
        try { return [.. System.IO.Directory.EnumerateFiles(Directory, pattern)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The agent ids (mark file names) of subagents running now across every CLI.</summary>
    public IReadOnlyList<string> AliveSubagentIds(DateTime nowUtc) =>
        [.. SubagentMarks().Where(f => SubagentAlive(f, nowUtc, idle: true)).Select(f => Path.GetFileName(f))];

    /// <summary>The subagent mark files; none when the folder is gone or goes while it is listed (a login's folder removed under
    /// the daemon's tick).</summary>
    private List<string> SubagentMarks()
    {
        try { return System.IO.Directory.Exists(SubagentDirectory) ? [.. System.IO.Directory.EnumerateFiles(SubagentDirectory)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The subagents running now, each with the CLI that runs it (its mark's process id; null when none was recorded).</summary>
    public IReadOnlyList<(string Agent, int? Cli)> AliveSubagents(DateTime nowUtc) => [.. AliveSubagentIds(nowUtc).Select(id =>
        (id, int.TryParse(ReadOrEmpty(Path.Combine(SubagentDirectory, id)).Trim(), out var pid) && pid > 0 ? pid : (int?)null))];

    /// <param name="idle">Also count one whose transcript has gone quiet (<see cref="SubagentIdleLife"/>) as stopped. The mark
    /// itself is only deleted by the old rules (its CLI closed, or <see cref="SubagentMarkLife"/>), so a quiet one that
    /// turns out to be alive counts again as soon as it writes.</param>
    private bool SubagentAlive(string mark, DateTime nowUtc, bool idle)
    {
        try
        {
            if (nowUtc - File.GetLastWriteTimeUtc(mark) > SubagentMarkLife) return false;
            if (idle && Activity.SubagentTranscripts.Find(ProjectsDir, Path.GetFileName(mark)) is { } transcript &&
                nowUtc - File.GetLastWriteTimeUtc(transcript) > SubagentIdleLife)
                return false;
            // No process id (the gate couldn't find its CLI): trust the age alone. Read shared: a hook may be mid-write
            // (bughunt 2026-10-28), and a sharing violation must not read as "the subagent is dead".
            return !int.TryParse(ReadShared(mark).Trim(), out var pid) || IsClaude(pid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Drops subagent marks whose stop never came (their CLI closed, or past <see cref="SubagentMarkLife"/>). Alone, for
    /// a Claude login's own folder (M.ORCH-T559), which keeps only its subagents' marks.</summary>
    public void PruneSubagentMarks()
    {
        foreach (var f in SubagentMarks().Where(f => !SubagentAlive(f, DateTime.UtcNow, idle: false)))
            try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Drops /pacing off marks whose CLI has closed, so a reused process id never inherits one, and
    /// subagent marks whose stop never came.</summary>
    public void PruneMarks()
    {
        PruneSubagentMarks();
        // The /allocate and /crossrepo marks a hook kept as files while the database was held (or from before it) are read in
        // first (M.ORCH-T528), then a closed CLI's rows go with its files.
        CliMarks.ReadIn(Directory);
        CliMarks.Prune(IsClaude);
        SessionStates.ReadIn(Directory);
        if (!System.IO.Directory.Exists(Directory)) return;
        foreach (var prefix in new[] { "unthrottled-", "crossrepo-", "allocate-", "noallocate-", "foreman-", "switch-", "pacing-default-" })
            foreach (var f in DirectoryFiles(prefix + "*"))
            {
                // A read-in mark's .bak and a removal's .cleared go when their CLI does.
                var rest = Path.GetFileName(f)[prefix.Length..];
                foreach (var suffix in new[] { ".bak", CliMarks.ClearedSuffix })
                    if (rest.EndsWith(suffix, StringComparison.Ordinal)) rest = rest[..^suffix.Length];
                var alive = int.TryParse(rest, out var pid) && IsClaude(pid);
                if (!alive) try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
    }

    /// <summary>The CLIs /allocate is on in (by process id), and the repos each works through its own subagents ("*": all):
    /// their <c>cli_marks</c> rows, or <c>allocate-&lt;pid&gt;</c> files not read in yet (<see cref="CliMarks"/>).</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>> AllocateClis() => CliMarks.Read(Directory, CliMarks.Allocate)
        .Where(x => IsClaude(x.Key))
        .ToDictionary(x => x.Key, x => (IReadOnlyList<string>)[.. x.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]);

    /// <summary>The repos the CLI <paramref name="pid"/>'s /crossrepo names (M.ORCH-T1258); null when it has no /crossrepo mark,
    /// so /allocate and next are bounded by nothing but their own repo list.</summary>
    public IReadOnlyList<string>? CrossRepoOf(int pid) =>
        CliMarks.Read(Directory, CliMarks.Crossrepo).TryGetValue(pid, out var v)
            && v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } names ? names : null;

    /// <summary>The one other repo the CLI <paramref name="pid"/> works while its own are dry (<see cref="CliMarks.Switch"/>,
    /// M.ORCH-T5654); null while it works its own.</summary>
    public string? SwitchOf(int pid) => SwitchClis().GetValueOrDefault(pid);

    /// <summary>Every running CLI that works another repo while its own are dry (by process id), and that repo.</summary>
    public IReadOnlyDictionary<int, string> SwitchClis() => CliMarks.Read(Directory, CliMarks.Switch)
        .Where(x => x.Value.Trim().Length > 0 && IsClaude(x.Key)).ToDictionary(x => x.Key, x => x.Value.Trim());

    /// <summary>When /allocate turned on in each CLI that has it on (M.ORCH-T558: it warms up from then), by process id.</summary>
    public IReadOnlyDictionary<int, DateTime> AllocateSince() => CliMarks.Since(Directory, CliMarks.Allocate);

    private static string ReadOrEmpty(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Whether the CLI <paramref name="pid"/> has a /pacing off mark, the same check the pace gate makes before skipping its holds.</summary>
    public bool IsUnthrottled(int pid) => File.Exists(Path.Combine(Directory, "unthrottled-" + pid));

    /// <summary>Where the context gate logs each time it kept a CLI going (or let one stop that insisted).</summary>
    public string KeepGoingLog => Path.Combine(Directory, "keep-going.jsonl");

    private long? keepGoingRead;

    /// <summary>What the context gate's keep-going did since the last call, one line each; the first call only
    /// remembers where the log ends, so a restart doesn't repeat old entries.</summary>
    public IReadOnlyList<string> KeepGoingSince()
    {
        try
        {
            // Gone (pruned after a quiet week): whatever log the hook starts next is all new, not read from the old one's end (M.ORCH-T380).
            if (!File.Exists(KeepGoingLog)) { keepGoingRead = 0; return []; }
            using var f = new FileStream(KeepGoingLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (keepGoingRead is not { } from || from > f.Length) { keepGoingRead = f.Length; return []; }
            f.Seek(from, SeekOrigin.Begin);
            var text = new StreamReader(f).ReadToEnd();
            var complete = text.LastIndexOf('\n') + 1; // a line still being written waits for the next call
            keepGoingRead = from + System.Text.Encoding.UTF8.GetByteCount(text[..complete]);
            return [.. text[..complete].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Describe).OfType<string>()];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

        static string? Describe(string line)
        {
            try
            {
                using var j = JsonDocument.Parse(line);
                var r = j.RootElement;
                // A non-object line or a non-string provider threw InvalidOperationException out of the whole read (M.ORCH-T1969).
                if (r.ValueKind != JsonValueKind.Object) return null;
                string S(string name) => r.TryGetProperty(name, out var v) ? v.ToString() : "?";
                var cli = r.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { } who && who != Providers.Claude ? $"{who} CLI" : "CLI";
                return S("action") == "let stop"
                    ? $"keep-going: let the {cli} in {S("repo")} stop ({S("why")}, {S("open")} open); it stopped again without doing anything, so it likely needs you"
                    : $"keep-going: told the {cli} in {S("repo")} to carry on ({S("why")}, {S("open")} tickets still open)";
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }
    }

    /// <summary>The standing <c>/allocate</c> order the context gate writes: the file is there while it's on.</summary>
    public const string AllocateFile = "allocate.order";

    /// <summary>Null while <c>/allocate</c> is off; otherwise the repos whose CLIs it works (<c>-repo=a,b</c>), empty for every open one.</summary>
    public IReadOnlyList<string>? AllocateOrder()
    {
        try
        {
            var path = Path.Combine(Directory, AllocateFile);
            return File.Exists(path)
                ? [.. File.ReadAllText(path).Split([',', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The sessions whose Claude CLI is running right now, each with whether its turn is running (true) or it's waiting
    /// for you (false): the newest session of every live CLI process, from the context gate's <c>.state.json</c> files
    /// written in the last day. A CLI that /clear-ed has several sessions; only its latest is the one on screen.
    /// </summary>
    public IReadOnlyDictionary<string, bool> LiveSessions(DateTime nowUtc)
    {
        if (!System.IO.Directory.Exists(Directory)) return new Dictionary<string, bool>();
        var newest = new Dictionary<int, (string Session, DateTime At, bool Busy)>();
        foreach (var info in ListStates(Directory))
        {
            try
            {
                var written = info.LastWriteTimeUtc;
                if (nowUtc - written > TimeSpan.FromDays(1)) continue;
                using var doc = JsonDocument.Parse(ReadListed(info));
                var root = doc.RootElement;
                if (!root.TryGetProperty("pid", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var pid)) continue;
                var busy = root.TryGetProperty("state", out var st) && IsBusyTurn(st.GetString(), DecidingOf(root), nowUtc);
                var session = info.Name[..^".state.json".Length];
                if (!newest.TryGetValue(pid, out var seen) || written > seen.At) newest[pid] = (session, written, busy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        }
        return newest.Where(kv => IsClaude(kv.Key)).ToDictionary(kv => kv.Value.Session, kv => kv.Value.Busy, StringComparer.Ordinal);
    }

    /// <summary>How long after the context gate's <c>asking</c> mark its transcript may still be written before the CLI counts as
    /// going again: the mark lands as the prompt shows, and the lines written just before it can share its second.</summary>
    internal static readonly TimeSpan AskingSlack = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The live CLIs' sessions genuinely blocked waiting on you (M.ORCH-T790), not merely idle at the end of a turn: holding on a
    /// permission prompt or an AskUserQuestion, or stopped because a /crossrepo or /allocate it needed is yours to type. The
    /// context gate marks each (<c>asking</c>) and clears the mark when the CLI goes on (its next tool result, prompt or stop);
    /// a mark whose transcript has been written since (an Esc that fires no hook) is gone too, so the flag drops as soon as
    /// the CLI is running again. Only each live CLI process's newest session counts, as in <see cref="LiveSessions"/>.
    /// </summary>
    public IReadOnlySet<string> AskingSessions(DateTime nowUtc, Func<int, bool>? alive = null) =>
        AskingQuestions(nowUtc, alive).Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>The longest <see cref="AskingQuestions"/> keeps of what a session asks, whatever its state file holds.</summary>
    public const int MaxAskingText = 200;

    /// <summary>
    /// <see cref="AskingSessions"/>, each with what it asks (M.ORCH-T3495): the context gate's <c>asking_text</c> beside its mark,
    /// the permission notification's own message or the question it put, from the hook's data only (never screen text), already
    /// masked of token shapes; one line of at most <see cref="MaxAskingText"/> characters, null when it kept none.
    /// </summary>
    public IReadOnlyDictionary<string, AskedPrompt> AskingQuestions(DateTime nowUtc, Func<int, bool>? alive = null)
    {
        var found = new Dictionary<string, AskedPrompt>(StringComparer.Ordinal);
        if (!System.IO.Directory.Exists(Directory)) return found;
        var newest = new Dictionary<int, (string Session, DateTime At, bool Asking, AskedPrompt Asked)>();
        foreach (var info in ListStates(Directory))
        {
            try
            {
                var written = info.LastWriteTimeUtc;
                if (nowUtc - written > TimeSpan.FromDays(1)) continue;
                using var doc = JsonDocument.Parse(ReadListed(info));
                var root = doc.RootElement;
                if (!root.TryGetProperty("pid", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var pid)) continue;
                var session = info.Name[..^".state.json".Length];
                if (!newest.TryGetValue(pid, out var seen) || written > seen.At) newest[pid] = (session, written, IsAsking(root), AskedPrompt.Of(session, root));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        }
        alive ??= IsClaude;
        foreach (var (pid, (session, _, asking, asked)) in newest)
            if (asking && alive(pid)) found[session] = asked;
        return found;
    }

    /// <summary>A state's <c>asking_text</c> as one line of printable characters, at most <see cref="MaxAskingText"/> long; null
    /// when it has none.</summary>
    internal static string? AskingTextOf(JsonElement state)
    {
        if (!state.TryGetProperty("asking_text", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() is not { } raw) return null;
        var line = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        line = new string([.. line.Where(c => !char.IsControl(c))]);
        if (line.Length > MaxAskingText) line = line[..(MaxAskingText - 1)] + "…";
        return line.Length > 0 ? line : null;
    }

    /// <summary>Whether a session's state still says it's blocked on you: its <c>asking</c> mark, with no transcript line
    /// written since (past <see cref="AskingSlack"/>).</summary>
    /// <summary>Whether a session's recorded turn state is busy: <c>busy</c>, unless it is the Stop hook's <c>deciding</c> mark
    /// (M.ORCH-T1036: the turn stays busy while the hook decides whether to send it on) older than the hook's timeout, which is a
    /// hook cut off there, and the turn ended with it.</summary>
    internal static bool IsBusyTurn(string? turn, DateTime? decidingUtc, DateTime nowUtc) =>
        turn == "busy" && (decidingUtc is not { } since || nowUtc - since <= DecidingLife);

    /// <summary>How long the Stop hook's <c>deciding</c> mark counts: its timeout, and a little over.</summary>
    internal static readonly TimeSpan DecidingLife = TimeSpan.FromSeconds(Setup.AgentGate.ContextHookTimeoutSeconds + 15);

    /// <summary>When a state's <c>deciding</c> mark was written; null when it has none.</summary>
    internal static DateTime? DecidingOf(JsonElement state) =>
        state.TryGetProperty("deciding", out var d) && d.ValueKind == JsonValueKind.String &&
        DateTime.TryParse(d.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    internal static bool IsAsking(JsonElement state)
    {
        if (!state.TryGetProperty("asking", out var a) || a.ValueKind != JsonValueKind.String ||
            !DateTime.TryParse(a.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var since))
            return false;
        if (state.TryGetProperty("transcript", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } transcript)
        {
            try
            {
                if (File.Exists(transcript) && File.GetLastWriteTimeUtc(transcript) > since + AskingSlack) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return true;
    }

    /// <summary>One session's turn as its <c>.state.json</c> says it now (M.ORCH-T1997): busy as <see cref="LiveSessions"/> judges
    /// it and asking as <see cref="AskingSessions"/> does, with what it asks as <see cref="AskingQuestions"/> keeps it (M.ORCH-T3527),
    /// read for that one file only, on an <c>agent-state</c> push. Null when it has no state file or was caught mid-write.</summary>
    public SessionTurn? ReadTurn(string sessionId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        try
        {
            var file = Path.Combine(Directory, sessionId + ".state.json");
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(ReadShared(file));
            var root = doc.RootElement;
            var busy = root.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String && IsBusyTurn(st.GetString(), DecidingOf(root), nowUtc);
            var asking = IsAsking(root);
            var asked = asking ? AskedPrompt.Of(sessionId, root) : null;
            return new(busy, asking, asked?.Text, asked?.Id, asking ? AskedPrompt.MarkOf(root) : null,
                asking ? AskedPrompt.QuestionsOf(root) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Whether <paramref name="sessionId"/>'s Claude CLI is still running, by the process id the context gate
    /// recorded for it (any session of a CLI that /clear-ed counts while the CLI does); null when none was recorded.</summary>
    public bool? SessionRunning(string sessionId)
    {
        try
        {
            var state = Path.Combine(Directory, sessionId + ".state.json");
            if (!File.Exists(state)) return null;
            using var doc = JsonDocument.Parse(ReadShared(state));
            return doc.RootElement.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pid)
                ? IsClaude(pid)
                : null;
        }
        // Caught mid-write: not known this time, and a folder whose session isn't known is only judged by how long it's been quiet.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>What the context gate records for a session billed to the subscription (its <c>auth</c>); anything else is not.</summary>
    public const string SubscriptionAuth = "subscription";

    private readonly Dictionary<string, (DateTime Stamp, string? Auth, string? ConfigDir)> auths = new(StringComparer.Ordinal);

    /// <summary>
    /// The sessions the context gate found billed elsewhere than the Claude subscription (an API key, a gateway, a cloud
    /// provider: see <c>session_auth</c> in the hooks), with how. Hooks see each CLI's own environment and the daemon
    /// doesn't, so this is how their tokens are left out of the subscription's windows. A session with no record counts.
    /// </summary>
    public IReadOnlyDictionary<string, string> OffSubscription()
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (session, known) in ReadAuths())
            if (known.Auth is { } auth && auth != SubscriptionAuth) found[session] = auth;
        return found;
    }

    /// <summary>
    /// The sessions running on a Claude login of their own (M.ORCH-T559: <c>CLAUDE_CONFIG_DIR</c> naming an
    /// <see cref="AccountDirs"/> folder, as the context gate records it), with that folder. Their tokens are their account's,
    /// so they're left out of the global login's budget and pace and counted in their own account's.
    /// </summary>
    public IReadOnlyDictionary<string, string> OnOwnLogin()
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (session, known) in ReadAuths())
            if (known.ConfigDir is { Length: > 0 } dir) found[session] = dir;
        return found;
    }

    private readonly object authsLock = new();

    /// <summary>A copy of the per-session auth readings, taken under a lock: the dashboard and the daemon both ask, and a shared
    /// dictionary read while the other refreshes it throws.</summary>
    private Dictionary<string, (DateTime Stamp, string? Auth, string? ConfigDir)> ReadAuths()
    {
        lock (authsLock) return new Dictionary<string, (DateTime Stamp, string? Auth, string? ConfigDir)>(ReadAuthsLocked());
    }

    private Dictionary<string, (DateTime Stamp, string? Auth, string? ConfigDir)> ReadAuthsLocked()
    {
        if (!System.IO.Directory.Exists(Directory)) return auths;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var info in ListStates(Directory))
        {
            var session = info.Name[..^".state.json".Length];
            seen.Add(session);
            try
            {
                var stamp = info.LastWriteTimeUtc;
                if (!auths.TryGetValue(session, out var known) || known.Stamp != stamp)
                {
                    using var doc = JsonDocument.Parse(ReadListed(info));
                    var root = doc.RootElement;
                    known = (stamp, root.TryGetProperty("auth", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null,
                        root.TryGetProperty("config_dir", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null);
                    auths[session] = known;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                // Kept as last read: a state file being replaced isn't a session that changed how it's billed.
            }
        }
        foreach (var gone in auths.Keys.Where(k => !seen.Contains(k)).ToList()) auths.Remove(gone);
        return auths;
    }

    /// <summary>Whether <paramref name="pid"/> is a running Claude CLI.</summary>
    public static bool IsClaude(int pid)
    {
        if (pid <= 0) return false;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return Providers.IsClaudeProcess(p.ProcessName); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Whether the CLI process a session recorded still runs, whichever product it is (Claude, Codex, Kimi, Gemini, agy:
    /// they all run the one context gate, which records the CLI's own pid). A process that started after the session's last turn
    /// is another program that reused the pid. One whose start can't be read (a system service such as svchost, which often takes a
    /// dead CLI's pid, or an elevated process) counts only when its name is a CLI's.</summary>
    public static bool IsCliRunning(int pid, DateTime lastTurnUtc)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            try
            {
                return lastTurnUtc == DateTime.MinValue ? IsCliName(p.ProcessName) : p.StartTime.ToUniversalTime() <= lastTurnUtc + PidReuseSlack;
            }
            catch (System.ComponentModel.Win32Exception) { return IsCliName(p.ProcessName); }
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>The process names the CLIs that run the context gate go by (Gemini's runs as node).</summary>
    private static readonly HashSet<string> CliNames = new(["codex", "kimi", "gemini", "node", "agy", "antigravity"], StringComparer.OrdinalIgnoreCase);

    private static bool IsCliName(string processName) => Providers.IsClaudeProcess(processName) || CliNames.Contains(processName);

    /// <summary>How far a process's start may trail the turn that recorded it, for clock rounding, before it's taken as a reused pid.</summary>
    private static readonly TimeSpan PidReuseSlack = TimeSpan.FromMinutes(1);

    /// <summary>Drops files for sessions not heard from in a week, so the folder doesn't grow forever.</summary>
    public void Prune(DateTime nowUtc)
    {
        SessionStates.Prune(nowUtc - TimeSpan.FromDays(7)); // their rows go with their files (M.ORCH-T528)
        if (!System.IO.Directory.Exists(Directory)) return;
        // A CLI's own /allocate, /allocate off, /pacing off and /crossrepo marks are written once and live as long as it does,
        // however long that is; PruneMarks drops them when the CLI closes. A week-old noallocate mark dropped here let the default
        // switch /allocate back on in a CLI where it was typed off (M.ORCH-T484). The billing mode holds until it's switched,
        // however long (M.ORCH-T436), and when a key was set aside is needed as long as a CLI started on it before then runs,
        // however long (M.ORCH-T457).
        foreach (var f in DirectoryFiles().Where(f => Path.GetFileName(f) is var n && n != AllocateFile &&
                     n != Billing.BillingModeFile.FileName && n != Setup.AgentGate.ApiKeySetAsideName &&
                     !n.StartsWith("unthrottled-", StringComparison.Ordinal) && !n.StartsWith("crossrepo-", StringComparison.Ordinal) &&
                     !n.StartsWith("allocate-", StringComparison.Ordinal) && !n.StartsWith("noallocate-", StringComparison.Ordinal) && !n.StartsWith("foreman-", StringComparison.Ordinal) &&
                     !n.StartsWith("switch-", StringComparison.Ordinal) && !n.StartsWith("pacing-default-", StringComparison.Ordinal)))
            try { if (nowUtc - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(7)) File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
