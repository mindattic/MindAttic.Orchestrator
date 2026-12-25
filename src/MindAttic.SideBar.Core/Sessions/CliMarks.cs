using System.Data.Common;
using MindAttic.SideBar.Settings;

namespace MindAttic.SideBar.Sessions;

/// <summary>
/// Each CLI's /allocate, /allocate off and /crossrepo marks (M.ORCH-T528): rows of the orchestrator database's
/// <c>cli_marks</c> (schema step 6), one per kind and CLI process, which the hooks write too; they're SQL Server's, keyed by
/// machine, once it is configured, else the machine-local file's (<see cref="OrchestratorDb.OpenMachine"/>, M.ORCH-T5096). While the
/// database is held, missing or from before the table a hook writes the old <c>&lt;kind&gt;-&lt;pid&gt;</c> file instead
/// (a removal leaves <c>&lt;kind&gt;-&lt;pid&gt;.cleared</c>); every reader takes such a file over the row, and the daemon
/// reads them in (<see cref="ReadIn"/>), keeping each as .bak.
/// </summary>
public static class CliMarks
{
    /// <summary>The /allocate mark: the CLI auto-allocates its repo's tickets.</summary>
    public const string Allocate = "allocate";
    /// <summary>The /allocate off mark: the CLI was turned off, and stays off.</summary>
    public const string NoAllocate = "noallocate";
    /// <summary>The /crossrepo mark: the CLI may work other repos too.</summary>
    public const string Crossrepo = "crossrepo";
    /// <summary>The split mark (M.ORCH-T5332): the repos <c>orchestrator split</c> handed from this CLI to a new one, as a JSON
    /// object of repo to the new CLI's hosted session id. The prompt-submit gate routes a typed message naming one of them there.</summary>
    public const string Split = "split";
    /// <summary>The forward mark (M.ORCH-T5333): subagents still running in this CLI when <c>orchestrator split --forward-from</c>
    /// handed their repo to a new CLI, as a JSON object of agent id to the new CLI's hosted session id. The harness can't reparent a
    /// subagent, so the gate's SubagentStop sends that one's hand-back report to the new CLI and drops it from the mark.</summary>
    public const string Forward = "forward";
    /// <summary>The Foreman's mark (M.ORCH-T5549): the CLI's /allocate was turned on by the Foreman, not typed by you, so a turn
    /// of its that ends on a question to you is let stop. Any other change of its /allocate clears it.</summary>
    public const string Foreman = "foreman";
    /// <summary>The switch mark (M.ORCH-T5654): the one other repo an /allocate CLI whose own repos ran dry works for now.
    /// <c>orchestrator next</c> writes it; the CLI's folder doesn't move.</summary>
    public const string Switch = "switch";
    /// <summary>Every mark kind, as the <c>cli_marks</c> rows and the fallback files name them.</summary>
    public static readonly string[] Kinds = [Allocate, NoAllocate, Crossrepo, Split, Forward, Foreman, Switch];

    /// <summary>What a hook appends to a fallback mark file's name to record the mark's removal.</summary>
    public const string ClearedSuffix = ".cleared";

    /// <summary>The database the marks are kept in; replaceable for tests.</summary>
    internal static Func<OrchestratorDb> Db { get; set; } = () => new OrchestratorDb(OrchestratorDb.StatePath(JsonStore.LiveDirectory));

    /// <summary>Every CLI's mark of <paramref name="kind"/> (by process id, its text): the rows, with the files in
    /// <paramref name="directory"/> over them. The files are listed first, so one read in meanwhile is in the rows.</summary>
    public static IReadOnlyDictionary<int, string> Read(string directory, string kind) => Read(directory, kind, out _);

    /// <summary><see cref="Read(string, string)"/>; <paramref name="complete"/> is false when the rows couldn't be read, so a mark
    /// left out may still be there (M.ORCH-T5548: a missed <c>noallocate</c> must not read as "never turned off").</summary>
    public static IReadOnlyDictionary<int, string> Read(string directory, string kind, out bool complete)
    {
        var files = new Dictionary<int, string>();
        var cleared = new HashSet<int>();
        if (Directory.Exists(directory))
            foreach (var f in Marks(directory, kind))
            {
                var rest = Path.GetFileName(f)[(kind.Length + 1)..];
                if (IsPid(rest, out var pid)) { if (ReadText(f) is { } text) files[pid] = text; }
                else if (rest.EndsWith(ClearedSuffix, StringComparison.Ordinal) && IsPid(rest[..^ClearedSuffix.Length], out pid)) cleared.Add(pid);
            }
        var marks = new Dictionary<int, string>();
        foreach (var (pid, value) in Rows(kind, out complete))
            if (!cleared.Contains(pid)) marks[pid] = value;
        foreach (var (pid, value) in files) marks[pid] = value;
        return marks;
    }

    /// <summary>The rows of <paramref name="kind"/>; none when the database isn't there (a read never creates it), is held past
    /// its busy timeout, or is older.</summary>
    private static List<(int Pid, string Value)> Rows(string kind, out bool complete)
    {
        complete = true;
        var rows = new List<(int, string)>();
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return rows;
            using var connection = db.OpenMachine();
            rows.AddRange(Sql.Read(connection, null, $"SELECT pid, value FROM cli_marks WHERE {OrchestratorDb.Mine(connection)}kind = @kind;",
                r => (Sql.Int(r, 0), r.GetString(1)), ("@kind", kind), OrchestratorDb.MachineParameter));
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { complete = false; }
        return rows;
    }

    /// <summary>When each CLI's mark of <paramref name="kind"/> was first written (M.ORCH-T558: /allocate warms up from when it
    /// turned on), by process id, for the marks <see cref="Read"/> finds: the row's, or for a mark only a file in
    /// <paramref name="directory"/> holds (or one removed and written again while the database was held), the file's time.</summary>
    public static IReadOnlyDictionary<int, DateTime> Since(string directory, string kind)
    {
        var rows = new Dictionary<int, DateTime>();
        try
        {
            var db = Db();
            if (db.Server is not null || File.Exists(db.Path))
            {
                using var connection = db.OpenMachine();
                foreach (var (pid, at) in Sql.Read(connection, null,
                        $"SELECT pid, COALESCE(since, written_at) FROM cli_marks WHERE {OrchestratorDb.Mine(connection)}kind = @kind;",
                        r => (Sql.Int(r, 0), Sql.Real(r, 1)), ("@kind", kind), OrchestratorDb.MachineParameter))
                    rows[pid] = DateTime.UnixEpoch.AddSeconds(at);
            }
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { }
        var since = new Dictionary<int, DateTime>();
        foreach (var pid in Read(directory, kind).Keys)
        {
            var file = Path.Combine(directory, kind + "-" + pid);
            var at = FileTime(file);
            var cleared = File.Exists(file + ClearedSuffix);
            since[pid] = rows.TryGetValue(pid, out var row) && !(cleared && at is not null)
                ? at is { } t && t < row ? t : row
                : at ?? DateTime.UtcNow;
        }
        return since;
    }

    /// <summary>The kind's mark files; none when the folder goes while it is listed.</summary>
    private static List<string> Marks(string directory, string kind)
    {
        try { return [.. Directory.EnumerateFiles(directory, kind + "-*")]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static double Seconds(DateTime utc) => (utc - DateTime.UnixEpoch).TotalSeconds;

    private static DateTime? FileTime(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Reads every mark file in <paramref name="directory"/> into its row (a <c>.cleared</c> one removes the row), keeping each
    /// as .bak. The row is committed before the file is moved aside (M.ORCH-T540), so a reader always finds one or the other;
    /// a file a hook rewrote between the read and the move is put back for the next time. While the database can't take it,
    /// the file stays where it is. Nothing happens without a database: a read never creates it.
    /// </summary>
    public static void ReadIn(string directory)
    {
        if (!Directory.Exists(directory)) return;
        var db = Db();
        if (db.Server is null && !File.Exists(db.Path)) return;
        foreach (var kind in Kinds)
        {
            var files = Marks(directory, kind);
            var present = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                var rest = Path.GetFileName(f)[(kind.Length + 1)..];
                var clear = rest.EndsWith(ClearedSuffix, StringComparison.Ordinal);
                if (!IsPid(clear ? rest[..^ClearedSuffix.Length] : rest, out var pid)) continue;
                // Both a mark and its .cleared: the plain mark is the newer word (M.ORCH-T1978), so the clear is just dropped,
                // never applied after it (files run alphabetically, the upsert first).
                if (clear && (present.Contains(f[..^ClearedSuffix.Length]) || File.Exists(f[..^ClearedSuffix.Length])))
                {
                    try { File.Delete(f); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    continue;
                }
                var claim = $"{f}.{Environment.ProcessId}.reading";
                string text;
                try
                {
                    text = File.ReadAllText(f);
                    // A mark already there keeps when it was first written (M.ORCH-T558); a new one is from its file's time.
                    var since = Seconds(FileTime(f) ?? DateTime.UtcNow);
                    db.WriteMachine((connection, tx) =>
                    {
                        if (clear) Delete(connection, tx, kind, pid);
                        else Put(connection, tx, kind, pid, text, Seconds(DateTime.UtcNow), since);
                    });
                }
                catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException or AggregateException) { continue; }
                try
                {
                    File.Move(f, claim);
                    // A hook wrote it again after the read: that newer mark goes back to be read in next time.
                    if (!clear && File.ReadAllText(claim) != text) { if (!File.Exists(f)) File.Move(claim, f); else File.Delete(claim); }
                    else if (clear) File.Delete(claim);
                    else File.Move(claim, f + ".bak", overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    try { if (File.Exists(claim)) { if (!File.Exists(f)) File.Move(claim, f); else File.Delete(claim); } }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }

    /// <summary>Winds every CLI with /allocate currently on down at once (M.ORCH-T1468): each gets <c>noallocate</c>="wind" (so
    /// its own turn quicksaves once its last subagent lands, the same as /allocate off always has) and its <c>allocate</c> mark
    /// cleared -- the per-CLI effect of a typed <c>/allocate off -target=all</c>, written here directly to the database instead
    /// of through a CLI's own hook. Returns how many it reached. A mark a file holds (the database held elsewhere when a hook
    /// wrote it), which every reader takes over the row, is turned off the way a hook does while the database is held
    /// (M.ORCH-T1575): the file gives way to a <c>.cleared</c> one, and a <c>noallocate</c> file says "wind" too. Before, such a
    /// CLI kept /allocate on yet was counted as reached; one whose file can't be changed now isn't counted.</summary>
    public static int WindDownEverywhere(string directory)
    {
        var on = Read(directory, Allocate).Keys.ToList();
        if (on.Count == 0) return 0;
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return 0;
            db.WriteMachine((connection, tx) =>
            {
                foreach (var pid in on)
                {
                    Upsert(connection, tx, NoAllocate, pid, "wind");
                    Upsert(connection, tx, Allocate, pid, null);
                    Upsert(connection, tx, Foreman, pid, null);
                }
            });
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { return 0; }
        return on.Count(pid => WindDownFiles(directory, pid));
    }

    /// <summary>Turns off the file marks that would override <paramref name="pid"/>'s rows just written: its <c>allocate</c> file
    /// becomes <c>.cleared</c>, a <c>noallocate</c> file of its own says "wind", and its <c>noallocate</c> <c>.cleared</c> is gone.
    /// True when nothing file-held keeps it on.</summary>
    private static bool WindDownFiles(string directory, int pid)
    {
        var allocate = Path.Combine(directory, $"{Allocate}-{pid}");
        var noAllocate = Path.Combine(directory, $"{NoAllocate}-{pid}");
        try
        {
            // A .cleared left by an earlier /allocate on would hide the "wind" row just written from every reader (M.ORCH-T5323).
            File.Delete(noAllocate + ClearedSuffix);
            if (File.Exists(noAllocate)) File.WriteAllText(noAllocate, "wind");
            if (File.Exists(allocate))
            {
                File.WriteAllText(allocate + ClearedSuffix, "");
                File.Delete(allocate);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return !File.Exists(allocate); }
    }

    /// <summary>Turns /allocate on in CLI <paramref name="pid"/> for <paramref name="repos"/> (its <c>allocate</c> mark, any
    /// <c>noallocate</c> one gone), or with none off (<c>noallocate</c>="wind", <c>allocate</c> cleared), as the gate records a
    /// typed /allocate or /allocate off for that CLI (M.ORCH-T4096); its <c>foreman</c> mark goes. A mark a file holds is changed too, since every reader takes
    /// the file over the row. False when the database or such a file couldn't be written.</summary>
    public static bool SetAllocate(string directory, int pid, IReadOnlyList<string>? repos) => SetAllocate(directory, pid, repos, foremans: false);

    /// <summary><see cref="SetAllocate(string, int, IReadOnlyList{string})"/> by the Foreman (M.ORCH-T5554): the CLI's
    /// <see cref="Foreman"/> mark is written with it, on or off, so an off of the Foreman's is never taken for one you typed
    /// (<see cref="OwnerOff"/>). It never overrides yours: false, nothing changed, where you turned it off.</summary>
    public static bool SetAllocateAsForeman(string directory, int pid, IReadOnlyList<string>? repos) =>
        OwnerOff(directory) is { } off && !off.Contains(pid) && SetAllocate(directory, pid, repos, foremans: true);

    /// <summary>The CLIs you turned /allocate off in: every <see cref="NoAllocate"/> mark but the Foreman's own wind-downs
    /// (M.ORCH-T5554). Null when they couldn't be read.</summary>
    public static IReadOnlySet<int>? OwnerOff(string directory)
    {
        var off = Read(directory, NoAllocate, out var complete);
        if (!complete) return null;
        if (off.Count == 0) return new HashSet<int>();
        var foremans = Read(directory, Foreman, out complete);
        return complete ? off.Keys.Where(p => !foremans.ContainsKey(p)).ToHashSet() : null;
    }

    private static bool SetAllocate(string directory, int pid, IReadOnlyList<string>? repos, bool foremans)
    {
        var on = repos is { Count: > 0 } ? string.Join(",", repos) : null;
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return false;
            db.WriteMachine((connection, tx) =>
            {
                Upsert(connection, tx, NoAllocate, pid, on is null ? "wind" : null);
                Upsert(connection, tx, Allocate, pid, on);
                Upsert(connection, tx, Foreman, pid, foremans ? "on" : null);
            });
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { return false; }
        // A removal a hook left in a file, older than the mark just written, would hide it.
        if (foremans)
            try { File.Delete(Path.Combine(directory, $"{Foreman}-{pid}{ClearedSuffix}")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return on is null ? WindDownFiles(directory, pid) : TurnOnFiles(directory, pid, on);
    }

    /// <summary>Makes the file marks agree with <paramref name="pid"/>'s rows just written on: an <c>allocate</c> file holds
    /// <paramref name="repos"/> and its <c>.cleared</c> is gone, and a <c>noallocate</c> file becomes <c>.cleared</c>.</summary>
    private static bool TurnOnFiles(string directory, int pid, string repos)
    {
        var allocate = Path.Combine(directory, $"{Allocate}-{pid}");
        var noAllocate = Path.Combine(directory, $"{NoAllocate}-{pid}");
        try
        {
            File.Delete(allocate + ClearedSuffix);
            if (File.Exists(allocate)) File.WriteAllText(allocate, repos);
            if (File.Exists(noAllocate))
            {
                File.WriteAllText(noAllocate + ClearedSuffix, "");
                File.Delete(noAllocate);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The repos CLI <paramref name="pid"/> split off (repo to the new CLI's session id), from its <see cref="Split"/>
    /// mark; empty when it has none or the mark doesn't parse.</summary>
    public static IReadOnlyDictionary<string, string> Splits(string directory, int pid) =>
        Read(directory, Split).TryGetValue(pid, out var text) ? ParseSplits(text) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>A <see cref="Split"/> mark's text as repo to session; empty when it doesn't parse.</summary>
    public static Dictionary<string, string> ParseSplits(string? text)
    {
        var splits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return splits;
        try
        {
            if (System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(text) is { } parsed)
                foreach (var (repo, session) in parsed)
                    if (!string.IsNullOrWhiteSpace(repo) && !string.IsNullOrWhiteSpace(session)) splits[repo.Trim()] = session.Trim();
        }
        catch (System.Text.Json.JsonException) { }
        return splits;
    }

    /// <summary>Records that CLI <paramref name="pid"/> split <paramref name="repo"/> off to the new CLI's
    /// <paramref name="session"/> (M.ORCH-T5332), beside any repo it split off before (a repo split again points at the newer
    /// session). A mark a file holds is rewritten too, since every reader takes the file over the row. False when the database or
    /// such a file couldn't be written.</summary>
    public static bool AddSplit(string directory, int pid, string repo, string session)
    {
        if (pid <= 0 || string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(session)) return false;
        var splits = new Dictionary<string, string>(Splits(directory, pid), StringComparer.OrdinalIgnoreCase) { [repo.Trim()] = session.Trim() };
        var text = System.Text.Json.JsonSerializer.Serialize(splits);
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return false;
            db.WriteMachine((connection, tx) => Upsert(connection, tx, Split, pid, text));
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { return false; }
        var file = Path.Combine(directory, $"{Split}-{pid}");
        try
        {
            File.Delete(file + ClearedSuffix);
            if (File.Exists(file)) File.WriteAllText(file, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The subagents of CLI <paramref name="pid"/> whose hand-backs go to another CLI (agent id to that CLI's session id),
    /// from its <see cref="Forward"/> mark; empty when it has none or the mark doesn't parse.</summary>
    public static IReadOnlyDictionary<string, string> Forwards(string directory, int pid) =>
        Read(directory, Forward).TryGetValue(pid, out var text) ? ParseSplits(text) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records that the hand-backs of CLI <paramref name="pid"/>'s subagents <paramref name="agents"/> go to the new CLI's
    /// <paramref name="session"/> when they arrive (M.ORCH-T5333), beside any it forwards already (an agent named again points at
    /// the newer session). A mark a file holds is rewritten too. False when the database or such a file couldn't be written.</summary>
    public static bool AddForwards(string directory, int pid, IEnumerable<string> agents, string session)
    {
        var names = agents.Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        if (pid <= 0 || names.Count == 0 || string.IsNullOrWhiteSpace(session)) return false;
        var forwards = new Dictionary<string, string>(Forwards(directory, pid), StringComparer.OrdinalIgnoreCase);
        foreach (var agent in names) forwards[agent] = session.Trim();
        return WriteMark(directory, Forward, pid, System.Text.Json.JsonSerializer.Serialize(forwards));
    }

    /// <summary>Points CLI <paramref name="pid"/> at <paramref name="repo"/>, the one other repo it works while its own are dry
    /// (its <see cref="Switch"/> mark, M.ORCH-T5654), or with null back at its own alone. False when the database or a file holding
    /// the mark couldn't be written.</summary>
    public static bool SetSwitch(string directory, int pid, string? repo)
    {
        if (pid <= 0) return false;
        if (!string.IsNullOrWhiteSpace(repo)) return WriteMark(directory, Switch, pid, repo.Trim());
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return false;
            db.WriteMachine((connection, tx) => Upsert(connection, tx, Switch, pid, null));
            File.Delete(Path.Combine(directory, $"{Switch}-{pid}"));
            return true;
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException or AggregateException) { return false; }
    }

    /// <summary>Writes a mark's row and, when a file holds the mark, the file (its <c>.cleared</c> gone).</summary>
    private static bool WriteMark(string directory, string kind, int pid, string text)
    {
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return false;
            db.WriteMachine((connection, tx) => Upsert(connection, tx, kind, pid, text));
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { return false; }
        var file = Path.Combine(directory, $"{kind}-{pid}");
        try
        {
            File.Delete(file + ClearedSuffix);
            if (File.Exists(file)) File.WriteAllText(file, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Upsert(DbConnection connection, DbTransaction tx, string kind, int pid, string? value)
    {
        var now = Seconds(DateTime.UtcNow);
        if (value is null) Delete(connection, tx, kind, pid);
        else Put(connection, tx, kind, pid, value, now, now);
    }

    /// <summary>Writes <paramref name="kind"/>'s mark for <paramref name="pid"/>: a row already there keeps when it was first
    /// written (M.ORCH-T558), a new one takes <paramref name="since"/>.</summary>
    private static void Put(DbConnection connection, DbTransaction tx, string kind, int pid, string value, double at, double since)
    {
        if (Sql.Run(connection, tx,
                $"UPDATE cli_marks SET value = @value, written_at = @at, since = COALESCE(since, written_at) WHERE {OrchestratorDb.Mine(connection)}kind = @kind AND pid = @pid;",
                ("@value", value), ("@at", at), ("@kind", kind), ("@pid", (long)pid), OrchestratorDb.MachineParameter) > 0) return;
        var server = Sql.IsServer(connection);
        Sql.Run(connection, tx,
            $"INSERT INTO cli_marks ({(server ? "machine, " : "")}kind, pid, value, written_at, since) VALUES ({(server ? "@machine, " : "")}@kind, @pid, @value, @at, @since);",
            ("@kind", kind), ("@pid", (long)pid), ("@value", value), ("@at", at), ("@since", since), OrchestratorDb.MachineParameter);
    }

    private static void Delete(DbConnection connection, DbTransaction tx, string kind, int pid) =>
        Sql.Run(connection, tx, $"DELETE FROM cli_marks WHERE {OrchestratorDb.Mine(connection)}kind = @kind AND pid = @pid;",
            ("@kind", kind), ("@pid", (long)pid), OrchestratorDb.MachineParameter);

    /// <summary>Drops every row of a CLI process that <paramref name="alive"/> says has closed.</summary>
    public static void Prune(Func<int, bool> alive)
    {
        try
        {
            var db = Db();
            if (db.Server is null && !File.Exists(db.Path)) return;
            var dead = Kinds.SelectMany(k => Rows(k, out _).Select(r => r.Pid)).Distinct().Where(p => !alive(p)).ToList();
            if (dead.Count == 0) return;
            db.WriteMachine((connection, tx) =>
            {
                foreach (var pid in dead)
                    Sql.Run(connection, tx, $"DELETE FROM cli_marks WHERE {OrchestratorDb.Mine(connection)}pid = @pid;",
                        ("@pid", (long)pid), OrchestratorDb.MachineParameter);
            });
        }
        catch (Exception ex) when (ex is DbException or IOException or AggregateException) { }
    }

    private static bool IsPid(string text, out int pid) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out pid) && pid > 0;

    private static string? ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
