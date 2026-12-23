using System.Collections.Concurrent;
using System.Text;
using MindAttic.SideBar.Sessions;
using MindAttic.SideBar.Settings;
using MindAttic.SideBar.Term;

namespace MindAttic.SideBar.Foreman;

/// <summary>
/// Reads what <see cref="ForemanVerdict.Judge"/> judges (M.ORCH-T5548), cheaply enough for a pass every few seconds. Session state
/// files are read whole once, then only as a <see cref="FileSystemWatcher"/> says they changed, with a full reading every
/// <see cref="ActivityTunables.TranscriptFullCheck"/> and after the watcher loses events. A transcript is read only for a CLI whose
/// turn has ended, and then only what it has grown by. Marks, subagents and moves are read only while some CLI's turn has ended.
/// Not safe for two threads at once.
/// </summary>
public sealed class ForemanReads(ContextCycler cycler, JsonStore store, AccountDirs? accounts = null) : IDisposable
{
    private readonly AccountDirs accounts = accounts ?? new AccountDirs();

    /// <summary>The sessions this machine hosts (seam).</summary>
    internal Func<IReadOnlyList<TermSessionRecord>> Sessions { get; init; } = TermSessions.Enumerate;

    private readonly ConcurrentDictionary<string, byte> changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BusyClis.State> states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WakeLog> wakeLogs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, DateTime?> starts = [];
    private FileSystemWatcher? watcher;
    private volatile bool lost;
    private DateTime fullUtc = DateTime.MinValue;

    /// <summary>One reading of every hosted CLI.</summary>
    public ForemanReadings Read(OrchestratorSettings settings, DateTime nowUtc)
    {
        var sessions = Sessions();
        var clis = Clis(sessions);
        if (clis.Count == 0) return new(sessions, clis, [], [], new Dictionary<int, int>(), new HashSet<int>(), new HashSet<int>(), new Dictionary<int, IReadOnlyList<PendingWake>?>());
        RefreshStates(nowUtc);

        // Only what a CLI's own process wrote: a state from before it started is another process's that had its id.
        var mine = clis.Values.DistinctBy(c => c.Pid).ToDictionary(c => c.Pid, c => states.Values
            .Where(s => !s.Unreadable && s.Pid == c.Pid && (c.StartedUtc is not { } started || s.WrittenUtc >= started - BusyClis.StartSlack)).ToList());
        var ended = mine.Where(m => m.Value.MaxBy(s => s.WrittenUtc) is not { Turn: "busy" } newest || !ContextCycler.IsBusyTurn(newest.Turn, newest.DecidingUtc, nowUtc))
            .Select(m => m.Key).ToList();
        var relevant = states.Values.Where(s => s.Unreadable || (s.Pid is { } pid && mine.ContainsKey(pid))).ToList();
        if (ended.Count == 0) return new(sessions, clis, relevant, [], new Dictionary<int, int>(), new HashSet<int>(), new HashSet<int>(), new Dictionary<int, IReadOnlyList<PendingWake>?>());

        var off = CliMarks.Read(cycler.Directory, CliMarks.NoAllocate, out var complete);
        return new(sessions, clis, relevant, Subagents(nowUtc), BackgroundJobs.RunningByCli(cycler.Directory, nowUtc),
            new MoveLocks(store).All().Select(m => m.Pid).ToHashSet(), complete ? off.Keys.ToHashSet() : null, Wakes(ended, mine, settings, nowUtc));
    }

    /// <summary>The Claude CLI of each session that runs one, found under its CliHost (or as the host's own process).</summary>
    private Dictionary<string, BusyClis.Proc> Clis(IReadOnlyList<TermSessionRecord> sessions)
    {
        var found = new Dictionary<string, BusyClis.Proc>(StringComparer.OrdinalIgnoreCase);
        var hosts = sessions.Where(s => !s.Exited && !s.IsMenu && s.Id.Length > 0 && !BusyClis.IsAuthCommand(s.CommandLine)).GroupBy(s => s.HostPid).ToDictionary(g => g.Key, g => g.First());
        if (hosts.Count == 0) return found;
        IReadOnlyDictionary<int, (int Parent, string Exe)> tree;
        try { tree = ProcessTree.Snapshot(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return found; }
        foreach (var gone in starts.Keys.Where(p => !tree.ContainsKey(p)).ToList()) starts.Remove(gone);
        var hostPids = hosts.Keys.ToHashSet();
        foreach (var pid in tree.Where(p => ProcessTree.IsNamed(p.Value.Exe, "claude")).Select(p => p.Key).Order())
        {
            // One a Claude CLI started is part of the one above it.
            if (ProcessTree.ClaudeAncestor(pid, tree) is not null) continue;
            var host = hostPids.Contains(pid) ? pid : BusyClis.HostAncestor(pid, tree, hostPids, StartOf);
            if (host is { } h) found.TryAdd(hosts[h].Id, new BusyClis.Proc(pid, StartOf(pid), null, h));
        }
        return found;
    }

    private DateTime? StartOf(int pid)
    {
        if (starts.TryGetValue(pid, out var known)) return known;
        DateTime? at = null;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            at = p.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        return starts[pid] = at;
    }

    /// <summary>Brings <see cref="states"/> up to date: every file at first, after lost events and at each full check; between, only the
    /// ones that changed, and any that says it's asking, which its transcript growing ends with no hook run.</summary>
    private void RefreshStates(DateTime nowUtc)
    {
        if (lost) { watcher?.Dispose(); watcher = null; lost = false; }
        var watching = watcher is not null;
        watcher ??= TryWatch();
        if (!watching || nowUtc - fullUtc >= ActivityTunables.TranscriptFullCheck)
        {
            changed.Clear();
            var problems = new List<string>();
            var all = BusyClis.ReadStates(cycler, problems);
            states.Clear();
            foreach (var s in all) states[s.SessionId] = s;
            // A folder that couldn't be listed: every CLI's state is unknown, and it's read whole again next time.
            if (problems.Count > 0) states[""] = new BusyClis.State("", null, nowUtc, null, null, null, null, null, Unreadable: true);
            fullUtc = problems.Count > 0 ? DateTime.MinValue : nowUtc;
            return;
        }
        var due = states.Values.Where(s => s.AskingSinceUtc is not null || s.Unreadable).Select(s => s.SessionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in changed.Keys)
            if (changed.TryRemove(name, out _)) due.Add(name[..^SessionStates.Suffix.Length]);
        foreach (var session in due)
        {
            var file = Path.Combine(cycler.Directory, session + SessionStates.Suffix);
            DateTime written;
            try
            {
                if (!File.Exists(file)) { states.Remove(session); continue; }
                written = File.GetLastWriteTimeUtc(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { written = nowUtc; }
            states[session] = BusyClis.ReadState(file, session, written) ?? new BusyClis.State(session, null, written, null, null, null, null, null, Unreadable: true);
        }
    }

    private FileSystemWatcher? TryWatch()
    {
        FileSystemWatcher? w = null;
        try
        {
            if (!Directory.Exists(cycler.Directory)) return null;
            w = new FileSystemWatcher(cycler.Directory, "*" + SessionStates.Suffix)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, InternalBufferSize = 64 * 1024,
            };
            void Note(string? name) { if (name is not null && name.EndsWith(SessionStates.Suffix, StringComparison.OrdinalIgnoreCase)) changed[name] = 0; }
            w.Created += (_, e) => Note(e.Name);
            w.Changed += (_, e) => Note(e.Name);
            w.Deleted += (_, e) => Note(e.Name);
            w.Renamed += (_, e) => { Note(e.OldName); Note(e.Name); };
            w.Error += (_, _) => lost = true;
            w.EnableRaisingEvents = true;
            return w;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            w?.Dispose();
            return null;
        }
    }

    /// <summary>The subagents running now, from the global login's marks and every per-CLI login's.</summary>
    private List<BusyClis.Subagent> Subagents(DateTime nowUtc)
    {
        var found = new List<BusyClis.Subagent>();
        void Add(string login, ContextCycler marks) => found.AddRange(marks.AliveSubagents(nowUtc).Select(a => new BusyClis.Subagent(a.Agent, a.Cli, login)));
        Add("", cycler);
        IReadOnlyList<AccountDir> dirs;
        try { dirs = [.. accounts.All()]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return found; }
        foreach (var d in dirs) Add(d.Email, new ContextCycler(d.MarksDirectory) { ProjectsDir = cycler.ProjectsDir });
        return found;
    }

    /// <summary>The wakes each of <paramref name="ended"/> still holds, from every session its process ran (a <c>/clear</c> doesn't hide
    /// one); null for a CLI whose transcript couldn't be read.</summary>
    private Dictionary<int, IReadOnlyList<PendingWake>?> Wakes(IReadOnlyList<int> ended, IReadOnlyDictionary<int, List<BusyClis.State>> mine, OrchestratorSettings settings, DateTime nowUtc)
    {
        var wakes = new Dictionary<int, IReadOnlyList<PendingWake>?>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in ended)
        {
            List<PendingWake>? held = [];
            foreach (var state in mine[pid])
            {
                // A session with no transcript named has had no turn, so it scheduled nothing.
                if (state.Transcript is not { Length: > 0 } path) { if (state.Turn is null) continue; held = null; break; }
                used.Add(path);
                if (!wakeLogs.TryGetValue(path, out var log)) wakeLogs[path] = log = new WakeLog(path);
                if (log.Pending(nowUtc, settings) is not { } pending) { held = null; break; }
                held.AddRange(pending);
            }
            wakes[pid] = held;
        }
        foreach (var gone in wakeLogs.Keys.Where(k => !used.Contains(k) && !states.Values.Any(s => string.Equals(s.Transcript, k, StringComparison.OrdinalIgnoreCase))).ToList()) wakeLogs.Remove(gone);
        return wakes;
    }

    public void Dispose()
    {
        watcher?.Dispose();
        watcher = null;
    }

    /// <summary>One transcript's wakes, kept up by reading only what it has grown by.</summary>
    internal sealed class WakeLog(string path)
    {
        /// <summary>A line longer than this is a tool's output, never a cron's result or its prompt coming back.</summary>
        private const int LongestKept = 64 * 1024;

        private readonly List<string> lines = [];
        private IReadOnlyList<PendingWake> pending = [];
        private long offset;
        private bool cron;

        /// <summary>The wakes it held when it last grew (each says when it is due); null when it couldn't be read.</summary>
        public IReadOnlyList<PendingWake>? Pending(DateTime nowUtc, OrchestratorSettings settings)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return [];
                if (info.Length < offset) { (offset, cron) = (0, false); lines.Clear(); pending = []; }
                if (info.Length == offset) return pending;
                var had = lines.Count;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024))
                {
                    var end = LastLineEnd(stream, offset);
                    if (end <= offset) return pending;
                    stream.Position = offset;
                    using var reader = new StreamReader(stream, new UTF8Encoding(false));
                    for (var at = offset; at < end && reader.ReadLine() is { } line; at += Encoding.UTF8.GetByteCount(line) + 1) Keep(line);
                    offset = end;
                }
                if (lines.Count != had) pending = ParkCheck.Wakes(lines, nowUtc, settings);
                return pending;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        }

        private void Keep(string line)
        {
            var made = line.Contains("\"CronCreate\"", StringComparison.Ordinal);
            cron |= made;
            if (made || line.Contains("\"ScheduleWakeup\"", StringComparison.Ordinal) || line.Contains("\"CronDelete\"", StringComparison.Ordinal)
                || (cron && line.Length <= LongestKept && line.Contains("\"user\"", StringComparison.Ordinal))) lines.Add(line);
        }

        /// <summary>Just past the last line break after <paramref name="from"/>: a line still being written is left for next time.</summary>
        private static long LastLineEnd(FileStream stream, long from)
        {
            var buffer = new byte[64 * 1024];
            for (var end = stream.Length; end > from;)
            {
                var start = Math.Max(from, end - buffer.Length);
                stream.Position = start;
                var read = stream.ReadAtLeast(buffer.AsSpan(0, (int)(end - start)), (int)(end - start), throwOnEndOfStream: false);
                var last = buffer.AsSpan(0, read).LastIndexOf((byte)'\n');
                if (last >= 0) return start + last + 1;
                end = start;
            }
            return from;
        }
    }
}
