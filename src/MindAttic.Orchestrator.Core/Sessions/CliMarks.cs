using Microsoft.Data.Sqlite;
using MindAttic.Orchestrator.Settings;

namespace MindAttic.Orchestrator.Sessions;

/// <summary>
/// Each CLI's /allocate, /allocate off and /crossrepo marks (M.ORCH-T528): rows of the orchestrator database's
/// <c>cli_marks</c> (schema step 6), one per kind and CLI process, which the hooks write through stdlib sqlite3. While the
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
    /// <summary>Every mark kind, as the <c>cli_marks</c> rows and the fallback files name them.</summary>
    public static readonly string[] Kinds = [Allocate, NoAllocate, Crossrepo];

    /// <summary>What a hook appends to a fallback mark file's name to record the mark's removal.</summary>
    public const string ClearedSuffix = ".cleared";

    /// <summary>The database the marks are kept in; replaceable for tests.</summary>
    internal static Func<OrchestratorDb> Db { get; set; } = () => new OrchestratorDb(OrchestratorDb.StatePath(JsonStore.LiveDirectory));

    /// <summary>Every CLI's mark of <paramref name="kind"/> (by process id, its text): the rows, with the files in
    /// <paramref name="directory"/> over them. The files are listed first, so one read in meanwhile is in the rows.</summary>
    public static IReadOnlyDictionary<int, string> Read(string directory, string kind)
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
        foreach (var (pid, value) in Rows(kind))
            if (!cleared.Contains(pid)) marks[pid] = value;
        foreach (var (pid, value) in files) marks[pid] = value;
        return marks;
    }

    /// <summary>The rows of <paramref name="kind"/>; none when the database isn't there (a read never creates it), is held past
    /// its busy timeout, or is older.</summary>
    private static List<(int Pid, string Value)> Rows(string kind)
    {
        var rows = new List<(int, string)>();
        try
        {
            var db = Db();
            if (!File.Exists(db.Path)) return rows;
            using var connection = db.LocalStore.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT pid, value FROM cli_marks WHERE kind = $kind;";
            command.Parameters.AddWithValue("$kind", kind);
            using var r = command.ExecuteReader();
            while (r.Read()) rows.Add(((int)r.GetInt64(0), r.GetString(1)));
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException) { }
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
            if (File.Exists(db.Path))
            {
                using var connection = db.LocalStore.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT pid, COALESCE(since, written_at) FROM cli_marks WHERE kind = $kind;";
                command.Parameters.AddWithValue("$kind", kind);
                using var r = command.ExecuteReader();
                while (r.Read()) rows[(int)r.GetInt64(0)] = DateTime.UnixEpoch.AddSeconds(r.GetDouble(1));
            }
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException) { }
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
        if (!File.Exists(db.Path)) return;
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
                    db.LocalStore.Write((connection, tx) =>
                    {
                        using var command = connection.CreateCommand();
                        command.Transaction = tx;
                        // A mark already there keeps when it was first written (M.ORCH-T558); a new one is from its file's time.
                        command.CommandText = clear ? "DELETE FROM cli_marks WHERE kind = $kind AND pid = $pid;"
                            : "INSERT INTO cli_marks (kind, pid, value, written_at, since) VALUES ($kind, $pid, $value, $at, $since) " +
                              "ON CONFLICT (kind, pid) DO UPDATE SET value = excluded.value, written_at = excluded.written_at, " +
                              "since = COALESCE(cli_marks.since, cli_marks.written_at);";
                        command.Parameters.AddWithValue("$kind", kind);
                        command.Parameters.AddWithValue("$pid", pid);
                        command.Parameters.AddWithValue("$value", text);
                        command.Parameters.AddWithValue("$at", (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds);
                        command.Parameters.AddWithValue("$since", Seconds(FileTime(f) ?? DateTime.UtcNow));
                        command.ExecuteNonQuery();
                    }, dump: false);
                }
                catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException) { continue; }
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
            if (!File.Exists(db.Path)) return 0;
            db.LocalStore.Write((connection, tx) =>
            {
                foreach (var pid in on)
                {
                    Upsert(connection, tx, NoAllocate, pid, "wind");
                    Upsert(connection, tx, Allocate, pid, null);
                }
            }, dump: false);
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException) { return 0; }
        return on.Count(pid => WindDownFiles(directory, pid));
    }

    /// <summary>Turns off the file marks that would override <paramref name="pid"/>'s rows just written: its <c>allocate</c> file
    /// becomes <c>.cleared</c>, and a <c>noallocate</c> file of its own says "wind". True when nothing file-held keeps it on.</summary>
    private static bool WindDownFiles(string directory, int pid)
    {
        var allocate = Path.Combine(directory, $"{Allocate}-{pid}");
        var noAllocate = Path.Combine(directory, $"{NoAllocate}-{pid}");
        try
        {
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
    /// typed /allocate or /allocate off for that CLI (M.ORCH-T4096). A mark a file holds is changed too, since every reader takes
    /// the file over the row. False when the database or such a file couldn't be written.</summary>
    public static bool SetAllocate(string directory, int pid, IReadOnlyList<string>? repos)
    {
        var on = repos is { Count: > 0 } ? string.Join(",", repos) : null;
        try
        {
            var db = Db();
            if (!File.Exists(db.Path)) return false;
            db.LocalStore.Write((connection, tx) =>
            {
                Upsert(connection, tx, NoAllocate, pid, on is null ? "wind" : null);
                Upsert(connection, tx, Allocate, pid, on);
            }, dump: false);
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException) { return false; }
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

    private static void Upsert(SqliteConnection connection, SqliteTransaction tx, string kind, int pid, string? value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$pid", pid);
        if (value is null)
        {
            command.CommandText = "DELETE FROM cli_marks WHERE kind = $kind AND pid = $pid;";
        }
        else
        {
            command.CommandText = "INSERT INTO cli_marks (kind, pid, value, written_at, since) VALUES ($kind, $pid, $value, $at, $since) " +
                "ON CONFLICT (kind, pid) DO UPDATE SET value = excluded.value, written_at = excluded.written_at, " +
                "since = COALESCE(cli_marks.since, cli_marks.written_at);";
            var now = Seconds(DateTime.UtcNow);
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$at", now);
            command.Parameters.AddWithValue("$since", now);
        }
        command.ExecuteNonQuery();
    }

    /// <summary>Drops every row of a CLI process that <paramref name="alive"/> says has closed.</summary>
    public static void Prune(Func<int, bool> alive)
    {
        try
        {
            var db = Db();
            if (!File.Exists(db.Path)) return;
            var dead = Kinds.SelectMany(k => Rows(k).Select(r => r.Pid)).Distinct().Where(p => !alive(p)).ToList();
            if (dead.Count == 0) return;
            db.LocalStore.Write((connection, tx) =>
            {
                foreach (var pid in dead)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = tx;
                    command.CommandText = "DELETE FROM cli_marks WHERE pid = $pid;";
                    command.Parameters.AddWithValue("$pid", pid);
                    command.ExecuteNonQuery();
                }
            }, dump: false);
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException) { }
    }

    private static bool IsPid(string text, out int pid) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out pid) && pid > 0;

    private static string? ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
