using System.Data;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MindAttic.Log;
using MindAttic.Log.Extensions;
using MindAttic.Log.Migration;
using MindAttic.Log.Schema;
using MindAttic.SideBar.Settings;
using MindAttic.Vault.Paths;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MindAttic.SideBar;

/// <summary>
/// Wires MindAttic.Log, the workspace's one logging schema, for every orchestrator process. With SQL Server configured
/// (<see cref="OrchestratorServer.Configured"/>) its entries go to the <c>MindAttic_Log</c> table in the engine store's own
/// database through the library's SQL Server sink (M.ORCH-T5036); otherwise to the standalone <c>MindAttic.Log.db</c> under
/// Vault's shared roaming root. Entries pass through a bounded in-memory queue drained by a background thread, so a slow or
/// down store never holds up the caller: a full queue drops the newest entries and a failed batch is dropped by the sink. The
/// daemon, the dashboard and one-off CLI runs share the store, and each entry is tagged with its <c>Component</c>.
/// </summary>
public static class OrchestratorLog
{
    /// <summary>The application name the log entries are written under and the log database is named for.</summary>
    public const string Application = "MindAttic.Orchestrator";

    /// <summary>Phase 1's rolled-file directory — kept only so <see cref="Start"/> can migrate any
    /// history left there into the new standalone database.</summary>
    public static string Directory { get; } = Path.Combine(Platform.Paths.PlatformPaths.Current.LocalFolder, "logs");

    /// <summary>The log database every orchestrator process writes (open it with MindAttic.Log.Reader).</summary>
    public static string DbPath => VaultPaths.LoggingDbPath(Application);

    /// <summary>The engine store's SQL Server connection the log is written to, or null when this machine has none configured (a
    /// client, or no <c>database.json</c>) and the log stays in <see cref="DbPath"/>.</summary>
    public static string? ServerConnection =>
        Setup.MachineTopology.Current.UsesSqlServer && OrchestratorServer.Configured() is { Length: > 0 } c ? c : null;

    /// <summary>Points the static <see cref="Serilog.Log"/> at MindAttic.Log, tagging entries with <paramref name="component"/>, after moving any Phase 1 rolled files into the database. Call once, at the entry point.
    /// Its entries go under the Orchestrator's name, the engine's for good (M.ORCH-T4969).</summary>
    public static void Start(string component)
    {
        // A process that couldn't leave a job ends with it (M.ORCH-T5696): said in the log, never only on a console nobody reads.
        Term.Breakaway.FellBack = line => For("Breakaway").Warning("{Line:l}", line);
        var dbPath = DbPath;
        var server = ServerConnection;
        var settings = new JsonStore().TryLoadSettings(out var s) ? s : new OrchestratorSettings();
        var queue = settings.LogQueueMaxEvents;
        exitWait = TimeSpan.FromMilliseconds(Math.Max(0, settings.LogExitWaitMs));
        StartWith(component, server is null ? () => MigrateRolled(dbPath) : () => { }, config => config.WriteToMindAtticLog(new MindAtticLogOptions
        {
            Application = Application,
            DbPath = dbPath,
            ConnectionString = server,
            // On SQL Server the hourly Prune deletes in bounded batches; the library's own sweep is one unbounded DELETE.
            RetainedDays = server is null ? 365 : 0,
        }), Console.Error, queue, server is null ? null : inner => new Activity.HealthEvents.Sink(server, inner),
            settings.LogFloodBurst <= 0 || settings.LogFloodSeconds <= 0 ? null
                : inner => new LogFloodSink(inner, settings.LogFloodBurst, OrchestratorSettings.SecondsSpan(settings.LogFloodSeconds), settings.LogFloodKeys));
    }

    /// <summary>Whether the log database could be opened at <see cref="Start"/>; false while the process runs on the silent fallback.</summary>
    public static bool Available { get; private set; } = true;

    /// <summary><see cref="Start"/>'s body, its migration and sink passed in: a sink that can't load (e_sqlite3 missing or locked while a
    /// deploy replaces the files, a locked or unreadable database) leaves the process on a silent logger with one line on
    /// <paramref name="error"/>, never kills it (M.ORCH-T3544: the gateway's ui follow crashed in a loop mid-deploy). Returns
    /// <see cref="Available"/>.</summary>
    internal static bool StartWith(string component, Action migrate, Func<LoggerConfiguration, LoggerConfiguration> sink, TextWriter error, int queue = 0, Func<ILogEventSink, ILogEventSink>? tap = null,
        Func<ILogEventSink, ILogEventSink>? limit = null)
    {
        try
        {
            migrate();
            // M.ORCH-T3716: every entry passes RedactingLogSink before the sink, so no secret reaches the database.
            var inner = sink(new LoggerConfiguration().MinimumLevel.Information()).CreateLogger();
            // Fully qualified: inside MindAttic.Orchestrator, a bare "Log" means the MindAttic.Log namespace.
            ILogEventSink redacting = new RedactingLogSink(inner);
            if (tap is not null) redacting = tap(redacting);
            ILogEventSink head = queue > 0 ? new QueuedLogSink(redacting, queue) : redacting;
            // M.ORCH-T5568: a flood is collapsed before it reaches the queue, so it can't push other entries out of it.
            if (limit is not null) head = limit(head);
            Serilog.Log.Logger = new LoggerConfiguration().MinimumLevel.Information().Enrich.WithProperty("Component", component)
                .WriteTo.Sink(head).CreateLogger();
            return Available = true;
        }
        catch (Exception ex) when (CantLog(ex))
        {
            Serilog.Log.Logger = new LoggerConfiguration().Enrich.WithProperty("Component", component).CreateLogger();
            try { error.WriteLine($"MindAttic.Orchestrator: logging is off for this run, the log database can't be opened ({ex.GetBaseException().Message})"); }
            catch (IOException) { }
            return Available = false;
        }
    }

    /// <summary>A failure opening the log database that the process should outlive.</summary>
    internal static bool CantLog(Exception ex) =>
        ex is TypeInitializationException or DllNotFoundException or BadImageFormatException or SqliteException or SqlException or IOException or UnauthorizedAccessException or ArgumentException
        || (ex is System.Reflection.TargetInvocationException { InnerException: { } inner } && CantLog(inner));

    // Phase 2: carry forward any rows left in Phase 1's rolled MindAttic.Log.<yyyy-MM>.db
    // files (LogFileRoller is retired), then remove the now-empty rolled files. Idempotent and
    // a clean no-op on every later run.
    private static void MigrateRolled(string dbPath)
    {
        if (!System.IO.Directory.Exists(Directory)) return;
        foreach (var rolledFile in System.IO.Directory.GetFiles(Directory, "MindAttic.Log.*.db"))
        {
            MindAtticLogMigrator.MigrateFromSqliteAsync(rolledFile, dbPath, dropSource: true)
                .GetAwaiter().GetResult();
            SqliteConnection.ClearAllPools();
            try { File.Delete(rolledFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A logger whose entries land in the log's Category column as <paramref name="category"/>.</summary>
    public static ILogger For(string category) => Serilog.Log.ForContext(Constants.SourceContextPropertyName, category);

    /// <summary>Deletes log entries older than <paramref name="keepDays"/> (the library's own retention is a fixed 365 days, so
    /// the Vault setting <c>LogKeepDays</c> trims it shorter; M.ORCH-T1611). Returns rows deleted; 0 when keepDays is 0 or the
    /// database is busy or missing. Freed pages are reused by later inserts, so the file stops growing.
    /// M.ORCH-T5026: it deletes in batches of <c>LogPruneBatchRows</c>, each its own transaction, for at most
    /// <c>LogPruneMaxSeconds</c> (the rest waits for the next prune), so one huge DELETE no longer fills the WAL or holds the write
    /// lock; it makes sure the TimestampUtc index exists, waits <c>LogBusyTimeoutMs</c> for other writers, caps the WAL kept after
    /// a checkpoint at <c>LogWalLimitMb</c> and ends with <c>wal_checkpoint(TRUNCATE)</c>, so the WAL file shrinks back. On SQL Server
    /// (M.ORCH-T5036) the same batches are <c>DELETE TOP</c> of this application's rows, each statement waiting at most
    /// <c>LogBusyTimeoutMs</c>.</summary>
    public static int Prune(int keepDays, DateTime nowUtc, OrchestratorSettings? s = null)
    {
        s ??= new OrchestratorSettings();
        if (!Available) return 0;
        if (ServerConnection is { } server) return PruneServer(server, keepDays, nowUtc, s);
        if (!File.Exists(DbPath)) return 0;
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DbPath,
                Pooling = false,
                DefaultTimeout = Math.Max(1, (s.LogBusyTimeoutMs + 999) / 1000),
            }.ToString());
            connection.Open();
            Execute(connection, $"PRAGMA busy_timeout = {Math.Max(0, s.LogBusyTimeoutMs)}; PRAGMA journal_size_limit = {Math.Max(0L, s.LogWalLimitMb) * 1024 * 1024};");
            Execute(connection, $"CREATE INDEX IF NOT EXISTS IX_{LogSchema.TableName}_TimestampUtc ON {LogSchema.TableName}(TimestampUtc);");
            var deleted = 0;
            if (keepDays > 0)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = $"DELETE FROM {LogSchema.TableName} WHERE rowid IN (SELECT rowid FROM {LogSchema.TableName} WHERE TimestampUtc < $cut LIMIT $batch);";
                cmd.Parameters.AddWithValue("$cut", nowUtc.AddDays(-Math.Min(keepDays, 36500)).ToString("o", System.Globalization.CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$batch", Math.Max(1, s.LogPruneBatchRows));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int rows;
                do
                {
                    rows = cmd.ExecuteNonQuery();
                    deleted += rows;
                }
                while (rows >= Math.Max(1, s.LogPruneBatchRows) && clock.Elapsed < OrchestratorSettings.SecondsSpan(s.LogPruneMaxSeconds));
            }
            try { Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);"); }
            catch (SqliteException) { }
            return deleted;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException) { return 0; }
    }

    private static int PruneServer(string connectionString, int keepDays, DateTime nowUtc, OrchestratorSettings s)
    {
        if (keepDays <= 0) return 0;
        try
        {
            using var connection = new SqlConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandTimeout = Math.Max(1, (s.LogBusyTimeoutMs + 999) / 1000);
            cmd.CommandText = $"IF OBJECT_ID(N'dbo.{LogSchema.TableName}') IS NOT NULL DELETE TOP (@batch) FROM dbo.{LogSchema.TableName} WHERE Application = @application AND TimestampUtc < @cut;";
            cmd.Parameters.Add("@batch", SqlDbType.Int).Value = Math.Max(1, s.LogPruneBatchRows);
            cmd.Parameters.Add("@application", SqlDbType.NVarChar, 200).Value = Application;
            var cut = cmd.Parameters.Add("@cut", SqlDbType.DateTime2);
            cut.Scale = 3;
            cut.Value = nowUtc.AddDays(-Math.Min(keepDays, 36500));
            var deleted = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int rows;
            do
            {
                rows = cmd.ExecuteNonQuery();
                deleted += Math.Max(0, rows);
            }
            while (rows >= Math.Max(1, s.LogPruneBatchRows) && clock.Elapsed < OrchestratorSettings.SecondsSpan(s.LogPruneMaxSeconds));
            cmd.CommandText = $"IF OBJECT_ID(N'dbo.{Activity.HealthEvents.TableName}') IS NOT NULL DELETE FROM dbo.{Activity.HealthEvents.TableName} WHERE TimestampUtc < @cut;";
            cmd.ExecuteNonQuery();
            return deleted;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException) { return 0; }
    }

    /// <summary>The marker beside <see cref="DbPath"/> holding the last row id <see cref="MoveFileToServer"/> copied.</summary>
    internal static string MovedMarker(string dbPath) => dbPath + ".moved";

    /// <summary>
    /// Moves the standalone <c>MindAttic.Log.db</c> into SQL Server once the log is written there (M.ORCH-T5036): only this
    /// application's rows from the last <c>LogMoveKeepDays</c> are copied, in batches of <c>LogPruneBatchRows</c> by row id with
    /// the last id copied kept in <see cref="MovedMarker"/>, so a run cut short resumes where it stopped; the older history (the
    /// file had grown to ~18 GB) is not copied. Once every row in the window is in, the file and its WAL and SHM files are renamed
    /// aside to <c>*.retired-&lt;stamp&gt;</c>, never deleted. A file another process still holds open, or a store whose log table
    /// the live sink hasn't created yet, is tried again at the next call. Returns what it did, or null when there was nothing to do.
    /// </summary>
    public static string? MoveFileToServer(OrchestratorSettings s) =>
        ServerConnection is { } server ? MoveFileToServer(DbPath, server, Application, s, DateTime.UtcNow) : null;

    internal static string? MoveFileToServer(string dbPath, string connectionString, string application, OrchestratorSettings s, DateTime nowUtc)
    {
        if (!File.Exists(dbPath)) return null;
        var copied = 0L;
        try
        {
            var marker = MovedMarker(dbPath);
            long? last = File.Exists(marker) && long.TryParse(File.ReadAllText(marker).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : null;
            var batch = Math.Max(1, s.LogPruneBatchRows);
            using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                source.Open();
                if (last is null)
                {
                    using var first = source.CreateCommand();
                    first.CommandText = $"SELECT MIN(Id) FROM {LogSchema.TableName} WHERE TimestampUtc >= $cut;";
                    first.Parameters.AddWithValue("$cut", nowUtc.AddDays(-Math.Clamp(s.LogMoveKeepDays, 0, 36500)).ToString("o", CultureInfo.InvariantCulture));
                    last = first.ExecuteScalar() is long id ? id - 1 : long.MaxValue;
                }
                using var dest = new SqlConnection(connectionString);
                dest.Open();
                using (var exists = dest.CreateCommand())
                {
                    // The live sink creates the table at its first write; until then there is nowhere to move into.
                    exists.CommandText = $"SELECT OBJECT_ID(N'dbo.{LogSchema.TableName}');";
                    if (exists.ExecuteScalar() is null or DBNull) return null;
                }
                while (true)
                {
                    var table = new DataTable();
                    foreach (var (name, type) in Columns) table.Columns.Add(name, type);
                    var next = last.Value;
                    using (var select = source.CreateCommand())
                    {
                        select.CommandText = $"SELECT Id, TimestampUtc, Level, Application, Category, Message, MessageTemplate, Exception, PropertiesJson, CorrelationId, MachineName " +
                            $"FROM {LogSchema.TableName} WHERE Id > $last AND Application = $application ORDER BY Id LIMIT $batch;";
                        select.Parameters.AddWithValue("$last", last.Value);
                        select.Parameters.AddWithValue("$application", application);
                        select.Parameters.AddWithValue("$batch", batch);
                        using var r = select.ExecuteReader();
                        while (r.Read())
                        {
                            next = r.GetInt64(0);
                            if (!DateTime.TryParse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
                            table.Rows.Add(at.ToUniversalTime(), Convert.ToByte(r.GetValue(2), CultureInfo.InvariantCulture), r.GetString(3), Text(r, 4), r.IsDBNull(5) ? "" : r.GetString(5),
                                Text(r, 6), Text(r, 7), Text(r, 8), Text(r, 9), Text(r, 10));
                        }
                    }
                    if (next == last.Value) break;
                    if (table.Rows.Count > 0)
                    {
                        using var bulk = new SqlBulkCopy(dest) { DestinationTableName = "dbo." + LogSchema.TableName, BulkCopyTimeout = 0 };
                        foreach (var (name, _) in Columns) bulk.ColumnMappings.Add(name, name);
                        bulk.WriteToServer(table);
                        copied += table.Rows.Count;
                    }
                    last = next;
                    File.WriteAllText(marker, next.ToString(CultureInfo.InvariantCulture));
                }
            }
            SqliteConnection.ClearAllPools();
            var stamp = nowUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            foreach (var path in new[] { dbPath + "-wal", dbPath + "-shm", dbPath })
                if (File.Exists(path)) File.Move(path, $"{path}.retired-{stamp}");
            File.Delete(marker);
            return $"moved {copied:N0} log entries from the last {s.LogMoveKeepDays} days of {Path.GetFileName(dbPath)} into SQL Server and renamed it to {Path.GetFileName(dbPath)}.retired-{stamp}";
        }
        catch (Exception ex) when (ex is SqliteException or SqlException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"log move into SQL Server stopped after {copied:N0} entries, resumes next time: {ex.GetBaseException().Message}";
        }
    }

    private static readonly (string Name, Type Type)[] Columns =
    [
        ("TimestampUtc", typeof(DateTime)), ("Level", typeof(byte)), ("Application", typeof(string)), ("Category", typeof(string)),
        ("Message", typeof(string)), ("MessageTemplate", typeof(string)), ("Exception", typeof(string)), ("PropertiesJson", typeof(string)),
        ("CorrelationId", typeof(string)), ("MachineName", typeof(string)),
    ];

    private static object Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? DBNull.Value : r.GetString(i);

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Flushes and closes the log; call once, at exit.</summary>
    public static void Stop() => Serilog.Log.CloseAndFlush();

    private static TimeSpan exitWait = TimeSpan.FromMilliseconds(new OrchestratorSettings().LogExitWaitMs);

    /// <summary><see cref="Stop"/> for a one-off command: waits at most <c>LogExitWaitMs</c>, then lets the process end with the rest
    /// unwritten. A full flush can take over a minute while SQL Server is slow, which kept a closing tab's supervisor alive
    /// until it was killed (M.ORCH-T5563).</summary>
    public static void StopBriefly()
    {
        // A background thread, so a flush still running doesn't hold the process.
        var flush = new Thread(() => { try { Stop(); } catch (Exception) { } }) { IsBackground = true, Name = "Log flush at exit" };
        flush.Start();
        flush.Join(exitWait);
    }

    /// <summary>Hands entries to <paramref name="inner"/> on a background thread through a queue of at most <paramref name="capacity"/>
    /// entries (<c>LogQueueMaxEvents</c>), so the caller never waits on the store; a full queue drops the entry being written.</summary>
    private sealed class QueuedLogSink : ILogEventSink, IDisposable
    {
        private readonly ILogEventSink inner;
        private readonly Channel<LogEvent> queue;
        private readonly Task drain;

        public QueuedLogSink(ILogEventSink inner, int capacity)
        {
            this.inner = inner;
            queue = Channel.CreateBounded<LogEvent>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
            drain = Task.Factory.StartNew(Drain, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Emit(LogEvent logEvent) => queue.Writer.TryWrite(logEvent);

        private void Drain()
        {
            var reader = queue.Reader;
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (reader.TryRead(out var e))
                {
                    try { inner.Emit(e); }
                    catch (Exception) { } // logging never takes the process down
                }
        }

        public void Dispose()
        {
            queue.Writer.TryComplete();
            drain.Wait(TimeSpan.FromSeconds(10));
            (inner as IDisposable)?.Dispose();
        }
    }
}
